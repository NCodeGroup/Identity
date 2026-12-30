// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;

namespace NCode.Identity.Mail;

/// <summary>
/// Provides the registered <see cref="IMailComposer"/> of each model type and of each model name, so the sender refuses
/// a model that no composer handles before it queues it, and the delivery job composes the message of the model it
/// names.
/// </summary>
// See ADR-1532.
internal sealed class MailComposerRegistry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MailComposerRegistry"/> class, reading the registered composers
    /// once and indexing them by model type and by model name.
    /// </summary>
    /// <param name="composers">The registered composers, one per model type and model name.</param>
    /// <exception cref="InvalidOperationException">Thrown when a composer has no model name, or when more than one
    /// composer is registered for the same model type or the same model name.</exception>
    public MailComposerRegistry(IEnumerable<IMailComposer> composers)
    {
        ArgumentNullException.ThrowIfNull(composers);

        var composersByType = new Dictionary<Type, IMailComposer>();
        var composersByName = new Dictionary<string, IMailComposer>(StringComparer.Ordinal);
        foreach (var composer in composers)
        {
            var modelName = composer.ModelName;
            var modelType = composer.ModelType;
            if (string.IsNullOrWhiteSpace(modelName))
            {
                throw new InvalidOperationException(
                    $"The mail composer of the model type '{modelType}' has no model name."
                );
            }

            if (!composersByType.TryAdd(modelType, composer))
            {
                throw new InvalidOperationException(
                    $"More than one mail composer is registered for the model type '{modelType}'."
                );
            }

            if (!composersByName.TryAdd(modelName, composer))
            {
                throw new InvalidOperationException(
                    $"More than one mail composer is registered for the model name '{modelName}'."
                );
            }
        }

        ComposersByType = composersByType.ToFrozenDictionary();
        ComposersByName = composersByName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the registered composers, keyed by <see cref="IMailComposer.ModelType"/>.
    /// </summary>
    private FrozenDictionary<Type, IMailComposer> ComposersByType { get; }

    /// <summary>
    /// Gets the registered composers, keyed by <see cref="IMailComposer.ModelName"/>.
    /// </summary>
    private FrozenDictionary<string, IMailComposer> ComposersByName { get; }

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
