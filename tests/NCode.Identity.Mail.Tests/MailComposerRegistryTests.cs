// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.Mail.Tests;

public class MailComposerRegistryTests : BaseTests
{
    private sealed record FirstModel(string Value);

    private sealed record SecondModel(string Value);

    private IMailComposer CreateComposer(Type modelType, string modelName)
    {
        var mockComposer = CreateStrictMock<IMailComposer>();
        mockComposer.Setup(x => x.ModelType).Returns(modelType).Verifiable();
        mockComposer.Setup(x => x.ModelName).Returns(modelName).Verifiable();
        return mockComposer.Object;
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WithTwoComposersOfOneModel_Throws()
    {
        var first = CreateComposer(typeof(FirstModel), "first");
        var second = CreateComposer(typeof(FirstModel), "second");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new MailComposerRegistry([first, second])
        );

        Assert.Contains(typeof(FirstModel).ToString(), exception.Message);
    }

    [Fact]
    public void Constructor_WithTwoComposersOfOneModelName_Throws()
    {
        var first = CreateComposer(typeof(FirstModel), "first");
        var second = CreateComposer(typeof(SecondModel), "first");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new MailComposerRegistry([first, second])
        );

        Assert.Equal(
            "More than one mail composer is registered for the model name 'first'.",
            exception.Message
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_WithAComposerWithoutAModelName_Throws(string? modelName)
    {
        var composer = CreateComposer(typeof(FirstModel), modelName!);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new MailComposerRegistry([composer])
        );

        Assert.Equal(
            $"The mail composer of the model type '{typeof(FirstModel)}' has no model name.",
            exception.Message
        );
    }

    #endregion

    #region Get Tests

    [Fact]
    public void Get_WithoutAComposer_Throws()
    {
        var registry = new MailComposerRegistry([CreateComposer(typeof(FirstModel), "first")]);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            registry.Get(typeof(SecondModel))
        );

        Assert.Equal(
            $"No mail composer is registered for the model type '{typeof(SecondModel)}'.",
            exception.Message
        );
    }

    [Fact]
    public void Get_WithAComposer_ReturnsIt()
    {
        var first = CreateComposer(typeof(FirstModel), "first");
        var second = CreateComposer(typeof(SecondModel), "second");
        var registry = new MailComposerRegistry([first, second]);

        Assert.Same(second, registry.Get(typeof(SecondModel)));
        Assert.Same(first, registry.Get(typeof(FirstModel)));
    }

    [Fact]
    public void Get_WithAComposerOfTheModelName_ReturnsIt()
    {
        var first = CreateComposer(typeof(FirstModel), "first");
        var second = CreateComposer(typeof(SecondModel), "second");
        var registry = new MailComposerRegistry([first, second]);

        Assert.Same(second, registry.Get("second"));
        Assert.Same(first, registry.Get("first"));
    }

    [Fact]
    public void Get_WithoutAComposerOfTheModelName_Throws()
    {
        var registry = new MailComposerRegistry([CreateComposer(typeof(FirstModel), "first")]);

        var exception = Assert.Throws<InvalidOperationException>(() => registry.Get("second"));

        Assert.Equal(
            "No mail composer is registered for the model name 'second'.",
            exception.Message
        );
    }

    #endregion
}
