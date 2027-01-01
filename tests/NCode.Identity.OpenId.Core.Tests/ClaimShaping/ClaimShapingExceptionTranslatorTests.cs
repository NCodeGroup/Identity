// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Moq;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Messages;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingExceptionTranslatorTests : BaseTests
{
    #region TryTranslate Tests

    [Fact]
    public void TryTranslate_ClaimShapingException_IsServerError()
    {
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment
            .Setup(x => x.CreateError(It.IsAny<string>()))
            .Returns<string>(code => new DefaultOpenIdError(mockEnvironment.Object, code))
            .Verifiable();
        var translator = new ClaimShapingExceptionTranslator();
        var exception = new ClaimShapingException("shaper", ClaimShapingStages.IdToken, null);

        var translated = translator.TryTranslate(mockEnvironment.Object, exception, out var error);

        Assert.True(translated);
        Assert.NotNull(error);
        Assert.Equal(OpenIdProtocol.ErrorCodes.ServerError, error.Code);
        Assert.Equal(StatusCodes.Status500InternalServerError, error.StatusCode);
        Assert.Equal("A claim shaper failed.", error.Description);
        Assert.Same(exception, error.Exception);
    }

    #endregion
}
