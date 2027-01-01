// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveSecondFactorSetupTests
{
    #region Dispose Tests

    [Fact]
    public void Dispose_Always_DisposesTheKeyAndTheUri()
    {
        var setupKey = Secret.Create("KEY".AsSpan());
        var setupUri = Secret.Create("otpauth://totp/a".AsSpan());
        var setup = new InteractiveSecondFactorSetup(setupKey, setupUri);

        setup.Dispose();

        Assert.Throws<ObjectDisposedException>(() => setupKey.Reveal().Length);
        Assert.Throws<ObjectDisposedException>(() => setupUri.Reveal().Length);
    }

    #endregion
}
