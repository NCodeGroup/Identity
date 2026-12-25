// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.OpenId.GlobalDirectory.Server.Logging;
using NCode.Identity.OpenId.GlobalDirectory.Server.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Json;
using NCode.Jwt;
using NCode.Jwt.Validation;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.Tokens;

/// <summary>
/// Validates the <c>private_key_jwt</c> client assertion (RFC 7523) with which a cell authenticates at the directory's
/// token endpoint. The assertion's <c>iss</c> and <c>sub</c> are the cell's client identifier, the cell is registered
/// and not retired, its <c>aud</c> is the token endpoint URL or the directory's issuer, its <c>exp</c> lies at most
/// <see cref="MaxLifetime"/> ahead, within <see cref="ClockSkew"/>, it carries <c>nbf</c> and <c>iat</c>, a key of the
/// cell's registered key set signs it, and its <c>jti</c> is accepted once until it expires: the first use creates a
/// record in the <see cref="IRecordService"/> that lives until then.
/// </summary>
// See ADR-1536.
internal sealed class DirectoryClientAssertionValidator(
    TimeProvider timeProvider,
    ICellClientKeyStore store,
    IPublicJwksReader jwksReader,
    IAlgorithmCollectionProvider algorithmCollectionProvider,
    IJwtValidator jwtValidator,
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions,
    IOptions<DirectoryServerOptions> options,
    ILogger<DirectoryClientAssertionValidator> logger
)
{
    /// <summary>
    /// Gets how far ahead of the current time an assertion's <c>exp</c> may lie, beyond the <see cref="ClockSkew"/>
    /// that the check also tolerates.
    /// </summary>
    internal static TimeSpan MaxLifetime => TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets the clock skew that the assertion's <c>nbf</c>, <c>exp</c> and replay window tolerate.
    /// </summary>
    internal static TimeSpan ClockSkew => TimeSpan.FromSeconds(30);

    private const string InvalidDescription = "The assertion is invalid.";

    /// <summary>
    /// The kind of record the assertion replay keys hold.
    /// </summary>
    internal const string ReplayPurpose = "directory_assertion_jti";

    /// <summary>
    /// The segment after the host's keyspace that holds the directory's records.
    /// </summary>
    internal const string KeyspaceSegment = "directory";

    private TimeProvider TimeProvider { get; } = timeProvider;
    private ICellClientKeyStore Store { get; } = store;
    private IPublicJwksReader JwksReader { get; } = jwksReader;
    private IAlgorithmCollectionProvider AlgorithmCollectionProvider { get; } =
        algorithmCollectionProvider;
    private IJwtValidator JwtValidator { get; } = jwtValidator;
    private IRecordService RecordService { get; } = recordService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private DirectoryServerOptions Options { get; } = options.Value;
    private ILogger<DirectoryClientAssertionValidator> Logger { get; } = logger;

    /// <summary>
    /// Logs why an assertion is refused and creates the result that gives the caller only a fixed description.
    /// </summary>
    /// <param name="cellName">The cell the assertion names, or empty when unknown.</param>
    /// <param name="reason">The reason that is logged and never returned.</param>
    /// <returns>A failed result that carries only the fixed description.</returns>
    private DirectoryClientAssertionResult Refuse(string cellName, string reason) =>
        Refuse(cellName, reason, null);

    /// <summary>
    /// Logs why an assertion is refused, with the exception that caused it, and creates the result that gives the
    /// caller only a fixed description.
    /// </summary>
    /// <param name="cellName">The cell the assertion names, or empty when unknown.</param>
    /// <param name="reason">The reason that is logged and never returned.</param>
    /// <param name="exception">The exception that caused the refusal, or <c>null</c> when none did.</param>
    /// <returns>A failed result that carries only the fixed description.</returns>
    private DirectoryClientAssertionResult Refuse(
        string cellName,
        string reason,
        Exception? exception
    )
    {
        Logger.ClientAssertionRefused(cellName, reason, exception);
        return DirectoryClientAssertionResult.Fail(InvalidDescription);
    }

    /// <summary>
    /// Validates a client assertion.
    /// </summary>
    /// <param name="assertion">The compact JWT client assertion.</param>
    /// <param name="tokenEndpointUrl">The absolute URL of the token endpoint that received the assertion.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The result, which names the authenticated cell or the reason the assertion is refused.</returns>
    public async ValueTask<DirectoryClientAssertionResult> ValidateAsync(
        string assertion,
        string tokenEndpointUrl,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenEndpointUrl);
        if (
            string.IsNullOrEmpty(assertion)
            || !UnverifiedJwt.TryReadIssuer(assertion, out var issuer)
        )
            return Refuse(string.Empty, "The assertion is not a well-formed JWT.");

        if (
            !issuer.StartsWith(GlobalDirectoryProtocol.CellClientIdPrefix, StringComparison.Ordinal)
            || issuer.Length == GlobalDirectoryProtocol.CellClientIdPrefix.Length
        )
            return Refuse(
                string.Empty,
                "The assertion's issuer is not a cell's client identifier."
            );

        var cellName = issuer[GlobalDirectoryProtocol.CellClientIdPrefix.Length..];
        var jwks = await Store.GetCellClientKeysAsync(cellName, cancellationToken);
        if (jwks is not { } jwksElement)
            return Refuse(cellName, "The cell is not registered or is retired.");

        if (!JwksReader.TryRead(jwksElement, out var keys, out var keyError))
            return Refuse(cellName, $"The cell's registered keys are unusable: {keyError}");

        var algorithmCollection = AlgorithmCollectionProvider.Collection;
        var configuredAlgorithms = GlobalDirectoryProtocol.ClientAssertionSigningAlgorithms;
        var algorithms = new List<string>(configuredAlgorithms.Count);
        foreach (var name in configuredAlgorithms)
        {
            if (algorithmCollection.TryGetAsymmetricSignatureAlgorithm(name, out _))
                algorithms.Add(name);
        }
        var parameters = new JwtValidationParameters
        {
            ClockSkew = ClockSkew,
            ValidSignatureAlgorithms = algorithms,
            ValidKeyManagementAlgorithms = [],
            ValidContentEncryptionAlgorithms = [],
            ValidCompressionAlgorithms = [],
        }
            .UseValidationKeys(keys)
            .ValidateIssuer(issuer)
            .ValidateAudience(tokenEndpointUrl, Options.Issuer)
            .ValidateTokenLifetime(lifetime =>
            {
                lifetime.RequireNotBefore = true;
                lifetime.RequireIssuedAt = true;
            });

        var result = await JwtValidator.ValidateAsync(assertion, parameters, cancellationToken);
        if (!result.IsValid)
            return Refuse(cellName, "The assertion failed validation.", result.Exception);

        var payload = result.DecodedJwt.Payload;
        if (
            !payload.TryGetPropertyValue<string>(JoseClaimNames.Payload.Sub, out var subject)
            || !string.Equals(subject, issuer, StringComparison.Ordinal)
        )
            return Refuse(cellName, "The assertion's subject is not its issuer.");

        if (!payload.TryGetPropertyNumericDate(JoseClaimNames.Payload.Exp, out var expires))
            return Refuse(cellName, "The assertion has no expiry.");

        var now = TimeProvider.GetUtcNow();
        if (expires - now > MaxLifetime + ClockSkew)
            return Refuse(cellName, "The assertion's expiry is too far ahead.");

        if (
            !payload.TryGetPropertyValue<string>(JoseClaimNames.Payload.Jti, out var jti)
            || jti.Length == 0
        )
            return Refuse(cellName, "The assertion has no identifier.");

        if (!TimeToLive.TryCreateUntil(expires, now, ClockSkew, out var timeToLive))
            return Refuse(cellName, "The assertion has expired.");

        var replayKey = CreateReplayKey(cellName, jti);
        var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var created = await RecordService.CreateAsync(
            replayKey,
            ReadOnlyMemory<byte>.Empty,
            lifetime,
            options: null,
            cancellationToken
        );
        return created.IsWritten
            ? DirectoryClientAssertionResult.Success(cellName)
            : Refuse(cellName, "The assertion was used before.");
    }

    /// <summary>
    /// Creates the key of an assertion's replay record: the cell, then a digest of the <c>jti</c>, so a caller's
    /// <c>jti</c> cannot lengthen the key or collide with another cell's.
    /// </summary>
    /// <param name="cellName">The cell the assertion names.</param>
    /// <param name="jti">The assertion's identifier.</param>
    /// <returns>The key, in the host's keyspace and its <see cref="KeyspaceSegment"/>.</returns>
    private CoordinationKey CreateReplayKey(string cellName, string jti)
    {
        var jtiBytes = SecureEncoding.UTF8.GetBytes(jti);
        var digest = SHA256.HashData(jtiBytes);
        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );

        // Built on use, so composing the validator never reads the host options.
        var options = HostOptions.Value;
        var keyspace = new Keyspace(
            options.Cluster,
            [.. options.KeyspaceSegments, KeyspaceSegment]
        );
        return keyspace.CreateKey(ReplayPurpose, cellName, encodedDigest);
    }
}
