// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using NCode.Identity.Dispatch;

namespace NCode.Identity.Mail;

/// <summary>
/// The dispatch job, of the kind <c>mail-delivery</c>, that composes one mail message from its model at each delivery
/// attempt and delivers it through the registered <see cref="IMailTransport"/>. The job is plain data: the model's
/// stable name, which <see cref="IMailComposer.ModelName"/> gives, and the model as JSON, which the composer of that
/// name reads back as its <see cref="IMailComposer.ModelType"/>.
/// </summary>
/// <param name="ModelName">The stable name of the model, which names its composer.</param>
/// <param name="Model">The model, serialized with <see cref="ModelJsonOptions"/>.</param>
// See ADR-1532 and ADR-1558.
internal sealed record MailDeliveryJob(string ModelName, JsonElement Model) : IDispatchJob
{
    /// <summary>
    /// Gets the stable name of the kind of the job.
    /// </summary>
    public const string Kind = "mail-delivery";

    /// <summary>
    /// Gets the options with which a model is written into a job and read back from it.
    /// </summary>
    public static JsonSerializerOptions ModelJsonOptions { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Writes the members the record prints, which leave out the model, so the values it carries, such as a one-time
    /// code and the address it is mailed to, reach no log, debugger display or exception message.
    /// </summary>
    /// <param name="builder">The builder that receives the printed members.</param>
    /// <returns><see langword="true"/>, because members were written.</returns>
    // See ADR-1532.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ModelName = ").Append(ModelName);
        return true;
    }
}
