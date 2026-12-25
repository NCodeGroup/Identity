// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Cryptography;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;

namespace NCode.Identity.OpenId.Accounts.Authentication.EmailCodes;

/// <summary>
/// Provides the default <see cref="ILocalAccountEmailCodes"/>. It keeps each flow's state in an
/// <see cref="IRecordService"/> record of the tenant's keyspace that expires with the flow, so any node of the cell can
/// verify a code another node sent and one caller redeems it, and it counts the codes sent to an account with an
/// <see cref="ICounterService"/> counter every node shares. A flow keeps the code only as a SHA-256 hash of the handle
/// and the code, and it also holds the account identifier and the address the code was mailed to. A coordination call
/// that throws propagates the exception, so a flow fails closed.
/// </summary>
// See ADR-1533.
internal sealed class DefaultLocalAccountEmailCodes(
    IRecordService recordService,
    ICounterService counterService,
    IOptions<CoordinationHostOptions> hostOptions,
    IMailSender mailSender,
    ICryptoService cryptoService,
    TimeProvider timeProvider
) : ILocalAccountEmailCodes
{
    /// <summary>
    /// The number of guesses after which a flow ends.
    /// </summary>
    internal const int MaxAttempts = 5;

    /// <summary>
    /// The purpose of the key of a flow's state.
    /// </summary>
    internal const string FlowKeyPurpose = "email-code";

    /// <summary>
    /// The purpose of the key of the counter of the codes sent to an account.
    /// </summary>
    internal const string SendsKeyPurpose = "email-code-sends";

    /// <summary>
    /// The purpose of the key of the counter of the decoy flows started for an identifier.
    /// </summary>
    internal const string DecoySendsKeyPurpose = "email-code-decoy-sends";

    /// <summary>
    /// The message of the exception a send throws when a record already holds a flow under the handle it drew.
    /// </summary>
    private const string DuplicateFlowMessage = "An email code flow with the same handle exists.";

    /// <summary>
    /// The number of digits of a code.
    /// </summary>
    private const int CodeDigits = 6;

    /// <summary>
    /// Gets the exclusive upper bound of a code, the smallest number that has one digit more than a code.
    /// </summary>
    private static int CodeUpperBound { get; } = (int)Math.Pow(10, CodeDigits);

    /// <summary>
    /// Gets the window over which the codes sent to an account for one purpose are counted.
    /// </summary>
    private static TimeSpan SendsWindow { get; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets the time to live of the counter of the codes sent to an account for one purpose, <see cref="SendsWindow"/>.
    /// </summary>
    private static TimeToLive SendsTimeToLive { get; } = new(SendsWindow);

    /// <summary>
    /// Gets the lifetime of a decoy's counter and flow.
    /// </summary>
    /// <remarks>
    /// A decoy flow refuses every code, an expired flow refuses a code with the same <c>invalid_code</c>, and no
    /// response reads the decoy counter, so a minute is unobservable. It keeps a flood of distinct usernames from
    /// filling coordination state for an hour.
    /// </remarks>
    // See ADR-1533.
    internal static TimeSpan DecoyLifetime { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets the time to live of a decoy's counter, <see cref="DecoyLifetime"/>.
    /// </summary>
    private static TimeToLive DecoyTimeToLive { get; } = new(DecoyLifetime);

    /// <summary>
    /// Creates the key a flow's state is stored under, which names the purpose and the flow in the tenant's keyspace.
    /// </summary>
    /// <param name="keyspace">The keyspace of the tenant the flow belongs to.</param>
    /// <param name="purpose">The purpose of the code the flow mails.</param>
    /// <param name="flowId">The identifier of the flow.</param>
    /// <returns>The key of the flow.</returns>
    internal static CoordinationKey CreateFlowKey(
        Keyspace keyspace,
        string purpose,
        string flowId
    ) => CreateKey(keyspace, FlowKeyPurpose, purpose, flowId);

    /// <summary>
    /// Creates a key whose segments are a purpose and the base64url SHA-256 digest of its components, each written as
    /// its big-endian 32-bit UTF-8 byte count and its UTF-8 bytes, so a value a client supplies neither fills nor
    /// splits a segment.
    /// </summary>
    /// <param name="keyspace">The keyspace of the key.</param>
    /// <param name="purpose">The first segment, which names what the key holds.</param>
    /// <param name="components">The values the digest covers.</param>
    /// <returns>The key.</returns>
    // The digest of CoordinationKeys in NCode.Identity.OpenId.Authentication, which this assembly does not reference.
    internal static CoordinationKey CreateKey(
        Keyspace keyspace,
        string purpose,
        params ReadOnlySpan<string> components
    )
    {
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);

        foreach (var component in components)
        {
            var length = SecureEncoding.UTF8.GetByteCount(component);
            var lengthSpan = buffer.GetSpan(sizeof(int));
            BinaryPrimitives.WriteInt32BigEndian(lengthSpan, length);
            buffer.Advance(sizeof(int));
            SecureEncoding.UTF8.GetBytes(component, buffer);
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(buffer.WrittenSpan, digest);

        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );

        return keyspace.CreateKey(purpose, encodedDigest);
    }

    /// <summary>
    /// Creates the lifetime of a record that expires at an instant after now.
    /// </summary>
    /// <param name="expiresWhen">The instant the record expires.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The lifetime.</returns>
    private static RecordLifetime CreateLifetime(DateTimeOffset expiresWhen, DateTimeOffset now)
    {
        var timeToLive = new TimeToLive(expiresWhen - now);
        return RecordLifetime.ForTimeToLive(timeToLive);
    }

    /// <summary>
    /// Draws a code and hashes it together with the flow it belongs to. The six digits of the code live only in a stack
    /// buffer that is cleared before this method returns.
    /// </summary>
    /// <param name="flowId">The identifier of the flow the code belongs to.</param>
    /// <param name="code">The code that was drawn.</param>
    /// <returns>The SHA-256 hash of the flow and the code.</returns>
    private static EmailCodeHash CreateCode(string flowId, out int code)
    {
        code = RandomNumberGenerator.GetInt32(CodeUpperBound);

        Span<char> digits = stackalloc char[CodeDigits];
        using var digitsLifetime = digits.GetSecureLifetime();

        var formatted = new EmailCodeText(code).TryFormat(
            digits,
            out var written,
            format: default,
            CultureInfo.InvariantCulture
        );
        if (!formatted || written != CodeDigits)
        {
            throw new InvalidOperationException("The code does not format as six digits.");
        }

        var codeHash = default(EmailCodeHash);
        HashCode(flowId, digits, codeHash);
        return codeHash;
    }

    /// <summary>
    /// Selects the subject and the body format of the mail of a code by its purpose.
    /// </summary>
    /// <param name="purpose">The purpose of the code, one of the <see cref="EmailCodePurposes"/>.</param>
    /// <param name="messages">The messages of the locale that word the mail.</param>
    /// <returns>The subject and the composite format of the body.</returns>
    private static (string Subject, string BodyFormat) SelectMail(
        string purpose,
        InteractiveMessages messages
    ) =>
        purpose switch
        {
            EmailCodePurposes.VerifyEmail => (
                messages.VerificationMailSubject,
                messages.VerificationMailBodyFormat
            ),
            EmailCodePurposes.ResetPassword => (
                messages.PasswordResetMailSubject,
                messages.PasswordResetMailBodyFormat
            ),
            EmailCodePurposes.SignIn => (messages.SignInMailSubject, messages.SignInMailBodyFormat),
            _ => throw new ArgumentOutOfRangeException(
                nameof(purpose),
                purpose,
                "The purpose is not one of the email code purposes."
            ),
        };

    /// <summary>
    /// Hashes a code together with the flow it belongs to, so the state of a flow holds the hash and never the code.
    /// </summary>
    /// <param name="flowId">The identifier of the flow the code belongs to.</param>
    /// <param name="code">The code.</param>
    /// <param name="destination">The buffer that receives the SHA-256 hash of the flow and the code.</param>
    internal static void HashCode(string flowId, ReadOnlySpan<char> code, Span<byte> destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        using var flowOwner = SecureEncoding.UTF8.RentBytes(
            flowId,
            isSensitive: false,
            out Span<byte> flowBytes
        );
        hash.AppendData(flowBytes);

        hash.AppendData(":"u8);

        using var codeOwner = SecureEncoding.UTF8.RentBytes(
            code,
            isSensitive: true,
            out Span<byte> codeBytes
        );
        hash.AppendData(codeBytes);

        hash.GetHashAndReset(destination);
    }

    /// <summary>
    /// Writes the state of a flow as JSON into a buffer.
    /// </summary>
    /// <param name="state">The state to write.</param>
    /// <param name="buffer">The buffer that receives the JSON.</param>
    private static void WriteState(EmailCodeState state, IBufferWriter<byte> buffer)
    {
        using var writer = new Utf8JsonWriter(buffer);
        JsonSerializer.Serialize(writer, state, EmailCodeJsonContext.Default.EmailCodeState);
    }

    /// <summary>
    /// Hashes an identifier, lowercased, so a counter key never holds the identifier itself.
    /// </summary>
    /// <param name="identifier">The identifier to hash.</param>
    /// <returns>The hexadecimal SHA-256 hash of the lowercased identifier.</returns>
    private static string HashIdentifier(string identifier)
    {
        using var charsOwner = BufferFactory.Rent<char>(
            identifier.Length,
            isSensitive: false,
            out Span<char> lowered
        );
        var written = identifier.AsSpan().ToLowerInvariant(lowered);

        using var bytesOwner = SecureEncoding.UTF8.RentBytes(
            lowered[..written],
            isSensitive: false,
            out Span<byte> bytes
        );

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, digest);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.HexUpper);
    }

    private IRecordService RecordService { get; } = recordService;
    private ICounterService CounterService { get; } = counterService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private IMailSender MailSender { get; } = mailSender;
    private ICryptoService CryptoService { get; } = cryptoService;
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the keyspace of a tenant: the host's cluster and keyspace segments, then the tenant's identifier.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <returns>The keyspace.</returns>
    // A copy of TenantKeyspaces.ForTenant in NCode.Identity.OpenId.Authentication, which this assembly does not
    // reference: change both together.
    internal Keyspace ForTenant(string tenantId)
    {
        var options = HostOptions.Value;
        return new Keyspace(options.Cluster, [.. options.KeyspaceSegments, tenantId]);
    }

    /// <inheritdoc />
    public async ValueTask<string?> SendAsync(
        OpenIdContext openIdContext,
        string purpose,
        PersistedLocalAccount account,
        InteractiveLocale locale,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(account.Email))
        {
            throw new ArgumentException("The account has no email address.", nameof(account));
        }

        var tenant = openIdContext.Tenant;
        var settings = tenant.SettingsProvider.Collection;
        var now = TimeProvider.GetUtcNow();

        var sendsPerHour = settings.GetValue(OpenIdSettingKeys.EmailCodeSendsPerHour);
        var keyspace = ForTenant(tenant.TenantId);
        var sendsKey = CreateKey(keyspace, SendsKeyPurpose, purpose, account.LocalAccountId);
        var sends = await CounterService.IncrementAsync(
            sendsKey,
            amount: 1,
            SendsTimeToLive,
            options: null,
            cancellationToken
        );
        if (sends > sendsPerHour)
        {
            return null;
        }

        var lifetime = settings.GetValue(OpenIdSettingKeys.EmailCodeLifetime);
        var expiresWhen = now + lifetime;

        var flowId = CryptoService.GenerateUrlSafeKey();
        var codeHash = CreateCode(flowId, out var code);
        var state = new EmailCodeState(
            account.ConnectionId,
            account.LocalAccountId,
            account.Email,
            codeHash,
            Attempts: 0,
            expiresWhen
        );
        var flowKey = CreateFlowKey(keyspace, purpose, flowId);
        using var stateBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        WriteState(state, stateBuffer);
        var flowLifetime = CreateLifetime(expiresWhen, now);
        var created = await RecordService.CreateAsync(
            flowKey,
            stateBuffer.WrittenMemory,
            flowLifetime,
            options: null,
            cancellationToken
        );
        if (!created.IsWritten)
        {
            throw new InvalidOperationException(DuplicateFlowMessage);
        }

        var displayName = settings.GetValue(InteractiveSettingKeys.BrandingDisplayName);
        var fromDisplayName = string.IsNullOrEmpty(displayName) ? null : displayName;
        var (subject, bodyFormat) = SelectMail(purpose, locale.Messages);
        var lifetimeMinutes = (int)Math.Ceiling(lifetime.TotalMinutes);
        var mail = new LocalAccountCodeMail(
            account.Email,
            fromDisplayName,
            subject,
            bodyFormat,
            locale.LanguageTag,
            code,
            lifetimeMinutes
        );
        await MailSender.SendAsync(mail, cancellationToken);

        return flowId;
    }

    /// <inheritdoc />
    public async ValueTask<string> SendDecoyAsync(
        OpenIdContext openIdContext,
        string purpose,
        string identifier,
        CancellationToken cancellationToken
    )
    {
        var tenant = openIdContext.Tenant;

        // The decoy does the remote work of a send, so a request that mails nothing takes as long as one that does,
        // and it counts under a key of its own, so it never touches a real account's counter. See ADR-1533.
        var identifierHash = HashIdentifier(identifier);
        var keyspace = ForTenant(tenant.TenantId);
        var sendsKey = CreateKey(keyspace, DecoySendsKeyPurpose, purpose, identifierHash);
        await CounterService.IncrementAsync(
            sendsKey,
            amount: 1,
            DecoyTimeToLive,
            options: null,
            cancellationToken
        );

        return await AddDecoyFlowAsync(openIdContext, purpose, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<string> AddDecoyFlowAsync(
        OpenIdContext openIdContext,
        string purpose,
        CancellationToken cancellationToken
    )
    {
        var tenant = openIdContext.Tenant;
        var keyspace = ForTenant(tenant.TenantId);
        var now = TimeProvider.GetUtcNow();
        var expiresWhen = now + DecoyLifetime;

        var flowId = CryptoService.GenerateUrlSafeKey();

        // The code hash is random bytes, so no code verifies.
        var codeHash = new EmailCodeHash();
        RandomNumberGenerator.Fill(codeHash);
        var state = new EmailCodeState(
            ConnectionId: string.Empty,
            LocalAccountId: string.Empty,
            Email: string.Empty,
            codeHash,
            Attempts: 0,
            expiresWhen
        );
        var flowKey = CreateFlowKey(keyspace, purpose, flowId);
        using var stateBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        WriteState(state, stateBuffer);
        var flowLifetime = CreateLifetime(expiresWhen, now);
        var created = await RecordService.CreateAsync(
            flowKey,
            stateBuffer.WrittenMemory,
            flowLifetime,
            options: null,
            cancellationToken
        );
        if (!created.IsWritten)
        {
            throw new InvalidOperationException(DuplicateFlowMessage);
        }

        return flowId;
    }

    /// <inheritdoc />
    public async ValueTask<EmailCodeMatch?> VerifyAsync(
        OpenIdContext openIdContext,
        EmailCodeFlow flow,
        Secret<char> code,
        CancellationToken cancellationToken
    )
    {
        var keyspace = ForTenant(openIdContext.Tenant.TenantId);
        var key = CreateFlowKey(keyspace, flow.Purpose, flow.FlowId);
        var presentedHash = default(EmailCodeHash);
        var presentedCode = code.Reveal();
        HashCode(flow.FlowId, presentedCode, presentedHash);

        // Each guess is counted before it is judged, so at most five guesses are compared against one flow however
        // many race, and a lost swap reads the flow again.
        while (true)
        {
            var stored = await RecordService.ReadAsync(key, options: null, cancellationToken);
            if (stored is not { } value)
            {
                return null;
            }

            EmailCodeState? state;
            try
            {
                state = JsonSerializer.Deserialize(
                    value.Value.Span,
                    EmailCodeJsonContext.Default.EmailCodeState
                );
            }
            catch (JsonException)
            {
                // A stored flow that lacks a member, or holds a null where none is written, is malformed, so it
                // refuses every code. See ADR-1533.
                return null;
            }

            if (state is null)
            {
                return null;
            }

            // A flow whose expiry has passed by this node's clock refuses every code, so a refused swap below only ever
            // means that another guess changed or ended the flow. See ADR-1533.
            var now = TimeProvider.GetUtcNow();
            if (
                !TimeToLive.TryCreateUntil(
                    state.ExpiresWhen,
                    now,
                    TimeSpan.Zero,
                    out var timeToLive
                )
            )
            {
                return null;
            }

            if (state.Attempts >= MaxAttempts)
            {
                await RecordService.TakeAsync(key, options: null, cancellationToken);
                return null;
            }

            var attempts = state.Attempts + 1;
            var updatedState = state with { Attempts = attempts };
            using var updatedBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
            WriteState(updatedState, updatedBuffer);
            var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var swapped = await RecordService.CompareAndSwapAsync(
                key,
                value.Revision,
                updatedBuffer.WrittenMemory,
                lifetime,
                options: null,
                cancellationToken
            );
            if (!swapped.IsWritten)
            {
                continue;
            }

            var storedHash = state.CodeHash;
            if (CryptographicOperations.FixedTimeEquals(storedHash, presentedHash))
            {
                return new EmailCodeMatch(state.ConnectionId, state.LocalAccountId, state.Email);
            }

            if (attempts >= MaxAttempts)
            {
                await RecordService.TakeAsync(key, options: null, cancellationToken);
            }

            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> ConsumeAsync(
        OpenIdContext openIdContext,
        EmailCodeFlow flow,
        CancellationToken cancellationToken
    )
    {
        var keyspace = ForTenant(openIdContext.Tenant.TenantId);
        var key = CreateFlowKey(keyspace, flow.Purpose, flow.FlowId);
        var taken = await RecordService.TakeAsync(key, options: null, cancellationToken);
        return taken is not null;
    }
}
