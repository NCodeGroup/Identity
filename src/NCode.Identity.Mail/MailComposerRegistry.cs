// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;

namespace NCode.Identity.Mail;

/// <summary>
/// Provides the registered <see cref="IMailComposer"/> of each model type and of each model name, so the sender refuses
/// a model that no composer handles before it queues it, and the delivery job composes the message of the model it
/// names.
/// </summary>
/// <param name="composers">The registered composers, one per model type and model name.</param>
// See ADR-1532.
internal sealed class MailComposerRegistry(IEnumerable<IMailComposer> composers)
{
    /// <summary>
    /// Indexes the composers by the model type each one composes.
    /// </summary>
    /// <param name="composers">The registered composers.</param>
    /// <returns>The composers, keyed by <see cref="IMailComposer.ModelType"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when more than one composer is registered for the same model type.
    /// </exception>
    private static FrozenDictionary<Type, IMailComposer> CreateComposersByType(
        IEnumerable<IMailComposer> composers
    )
    {
        ArgumentNullException.ThrowIfNull(composers);

        var result = new Dictionary<Type, IMailComposer>();
        foreach (var composer in composers)
        {
            if (!result.TryAdd(composer.ModelType, composer))
            {
                throw new InvalidOperationException(
                    $"More than one mail composer is registered for the model type '{composer.ModelType}'."
                );
            }
        }

        return result.ToFrozenDictionary();
    }

    /// <summary>
    /// Indexes the composers by the stable name of the model each one composes.
    /// </summary>
    /// <param name="composers">The registered composers.</param>
    /// <returns>The composers, keyed by <see cref="IMailComposer.ModelName"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when more than one composer is registered for the same model name.
    /// </exception>
    private static FrozenDictionary<string, IMailComposer> CreateComposersByName(
        IEnumerable<IMailComposer> composers
    )
    {
        ArgumentNullException.ThrowIfNull(composers);

        var result = new Dictionary<string, IMailComposer>(StringComparer.Ordinal);
        foreach (var composer in composers)
        {
            if (!result.TryAdd(composer.ModelName, composer))
            {
                throw new InvalidOperationException(
                    $"More than one mail composer is registered for the model name '{composer.ModelName}'."
                );
            }
        }

        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private FrozenDictionary<Type, IMailComposer> ComposersByType { get; } =
        CreateComposersByType(composers);

    private FrozenDictionary<string, IMailComposer> ComposersByName { get; } =
        CreateComposersByName(composers);

    /// <summary>
    /// Gets the composer that composes models of type <paramref name="modelType"/>.
    /// </summary>
    /// <param name="modelType">The type of the model.</param>
    /// <returns>The registered <see cref="IMailComposer"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no composer is registered for
    /// <paramref name="modelType"/>.</exception>
    public IMailComposer Get(Type modelType)
    {
        ArgumentNullException.ThrowIfNull(modelType);

        if (ComposersByType.TryGetValue(modelType, out var composer))
            return composer;

        throw new InvalidOperationException(
            $"No mail composer is registered for the model type '{modelType}'."
        );
    }

    /// <summary>
    /// Gets the composer that composes the model named <paramref name="modelName"/>.
    /// </summary>
    /// <param name="modelName">The stable name of the model.</param>
    /// <returns>The registered <see cref="IMailComposer"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no composer is registered for
    /// <paramref name="modelName"/>.</exception>
    public IMailComposer Get(string modelName)
    {
        ArgumentNullException.ThrowIfNull(modelName);

        if (ComposersByName.TryGetValue(modelName, out var composer))
            return composer;

        throw new InvalidOperationException(
            $"No mail composer is registered for the model name '{modelName}'."
        );
    }
}
