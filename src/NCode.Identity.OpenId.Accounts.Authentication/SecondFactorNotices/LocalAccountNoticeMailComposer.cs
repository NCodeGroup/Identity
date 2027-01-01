// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Mime;
using NCode.Buffers;
using NCode.Identity.Mail;

namespace NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;

/// <summary>
/// Composes the plain-text mail that tells an end user what changed in their account from a
/// <see cref="LocalAccountNoticeMail"/> at each delivery attempt.
/// </summary>
// See ADR-1532 and ADR-1566.
internal sealed class LocalAccountNoticeMailComposer : MailComposer<LocalAccountNoticeMail>
{
    /// <summary>
    /// The character set of the body of a mail.
    /// </summary>
    private const string BodyCharset = "utf-8";

    /// <inheritdoc />
    public override string ModelName => "local-account-notice";

    /// <inheritdoc />
    public override ValueTask<MailMessage> ComposeAsync(
        LocalAccountNoticeMail model,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(model);

        var to = new MailAddress(model.To);
        var stream = BufferFactory.CreatePooledStream(isSensitive: false);
        try
        {
            using var bodyOwner = SecureEncoding.UTF8.RentBytes(
                model.Body,
                isSensitive: false,
                out Span<byte> bodyBytes
            );
            stream.Write(bodyBytes);
            stream.Position = 0;

            var message = new MailMessage
            {
                To = [to],
                FromDisplayName = model.FromDisplayName,
                Subject = model.Subject,
                TextBody = new StreamMailContent(stream, MediaTypeNames.Text.Plain, BodyCharset),
            };
            return ValueTask.FromResult(message);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
