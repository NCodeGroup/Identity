// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Json;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Describes a registered kind of dispatched job: its stable name, which a stored job carries in place of a CLR type
/// name, its job type, its options and the serializer of its jobs. <c>AddDispatchJobHandler</c> and
/// <c>AddDispatchJobKind</c> register a kind, and <see cref="IDispatchJobKindRegistry"/> finds it.
/// </summary>
// See ADR-1558.
[PublicAPI]
public abstract class DispatchJobKind
{
    /// <summary>
    /// Gets the most characters a kind's name holds: <c>100</c>.
    /// </summary>
    public const int MaxNameLength = 100;

    private protected DispatchJobKind(string name, Type jobType, DispatchJobKindOptions options)
    {
        Name = name;
        JobType = jobType;
        Options = options;
    }

    /// <summary>
    /// Gets the stable name of the kind.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the type of the jobs of the kind.
    /// </summary>
    public Type JobType { get; }

    /// <summary>
    /// Gets the options of the kind: its timeout and its concurrency descriptor.
    /// </summary>
    public DispatchJobKindOptions Options { get; }

    /// <summary>
    /// Determines whether <paramref name="name"/> is a valid kind name: <c>1</c> to <see cref="MaxNameLength"/>
    /// characters, lowercase ASCII letters and digits in words joined by <c>.</c> or <c>-</c>, starting with a letter.
    /// </summary>
    /// <param name="name">The name to check.</param>
    /// <returns><see langword="true"/> when the name is valid; otherwise, <see langword="false"/>.</returns>
    public static bool IsValidName(string? name)
    {
        if (
            string.IsNullOrEmpty(name)
            || name.Length > MaxNameLength
            || !char.IsAsciiLetterLower(name[0])
        )
            return false;

        var previousIsSeparator = false;
        foreach (var character in name)
        {
            var isSeparator = character is '.' or '-';
            if (isSeparator)
            {
                if (previousIsSeparator)
                    return false;
            }
            else if (!char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character))
            {
                return false;
            }

            previousIsSeparator = isSeparator;
        }

        return !previousIsSeparator;
    }

    /// <summary>
    /// Serializes a job of the kind into its schema-versioned, at-rest JSON form.
    /// </summary>
    /// <param name="job">The job, an instance of <see cref="JobType"/>.</param>
    /// <param name="serializer">The schema-versioned serializer of stored payloads.</param>
    /// <returns>The <see cref="JsonElement"/> that holds the serialized job.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="job"/> is not an instance of
    /// <see cref="JobType"/>.</exception>
    public abstract JsonElement Serialize(IDispatchJob job, IPersistedPayloadSerializer serializer);

    /// <summary>
    /// Deserializes a job of the kind from its schema-versioned, at-rest JSON form.
    /// </summary>
    /// <param name="payload">The <see cref="JsonElement"/> that holds the serialized job.</param>
    /// <param name="serializer">The schema-versioned serializer of stored payloads.</param>
    /// <returns>The job, an instance of <see cref="JobType"/>.</returns>
    /// <exception cref="JsonException">Thrown when the payload is not a job of the kind.</exception>
    public abstract IDispatchJob Deserialize(
        JsonElement payload,
        IPersistedPayloadSerializer serializer
    );
}

/// <summary>
/// Describes a registered kind whose jobs are of type <typeparamref name="TJob"/>.
/// </summary>
/// <typeparam name="TJob">The type of the jobs of the kind.</typeparam>
internal sealed class DispatchJobKind<TJob>(string name, DispatchJobKindOptions options)
    : DispatchJobKind(name, typeof(TJob), options)
    where TJob : class, IDispatchJob
{
    /// <summary>
    /// Gets the options with which the serializer writes a job of the kind and reads it back: the web defaults.
    /// </summary>
    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public override JsonElement Serialize(IDispatchJob job, IPersistedPayloadSerializer serializer)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(serializer);

        if (job is not TJob typedJob)
        {
            var jobType = job.GetType();
            throw new ArgumentException(
                $"The dispatch job kind '{Name}' serializes jobs of type '{typeof(TJob)}', not '{jobType}'.",
                nameof(job)
            );
        }

        return serializer.Serialize(typedJob, JsonOptions);
    }

    /// <inheritdoc />
    public override IDispatchJob Deserialize(
        JsonElement payload,
        IPersistedPayloadSerializer serializer
    )
    {
        ArgumentNullException.ThrowIfNull(serializer);

        return serializer.Deserialize<TJob>(payload, JsonOptions)
            ?? throw new JsonException($"The payload of a '{Name}' job holds no job.");
    }
}
