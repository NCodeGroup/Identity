// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;

/// <summary>
/// The model of a mail that tells an end user what changed in their account, which
/// <see cref="LocalAccountNoticeMailComposer"/> composes into a message at each delivery attempt. It holds no link, no
/// code and no secret.
/// </summary>
/// <param name="To">The address the mail is sent to.</param>
/// <param name="FromDisplayName">The display name of the sender, or <see langword="null"/> for the transport's
/// own.</param>
/// <param name="Subject">The subject of the mail, in the wording of the locale.</param>
/// <param name="Body">The body of the mail, in the wording of the locale.</param>
// See ADR-1566.
internal sealed record LocalAccountNoticeMail(
    string To,
    string? FromDisplayName,
    string Subject,
    string Body
)
{
    /// <summary>
    /// Writes the members the record prints, which leave out the address, so it reaches no log, debugger display or
    /// exception message.
    /// </summary>
    /// <param name="builder">The builder that receives the printed members.</param>
    /// <returns><see langword="true"/>, because members were written.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Subject = ").Append(Subject);
        return true;
    }
}
