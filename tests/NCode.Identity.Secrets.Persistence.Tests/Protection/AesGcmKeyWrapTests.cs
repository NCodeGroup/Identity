// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Secrets.Persistence.Protection;

public class AesGcmKeyWrapTests
{
    #region ComputeFingerprint Tests

    [Fact]
    public void ComputeFingerprint_WhenTheRootKeyIsFixed_ReturnsTheUnpaddedBase64UrlSha256()
    {
        byte[] rootKey = [.. Enumerable.Range(0, 32).Select(index => (byte)index)];

        var fingerprint = AesGcmKeyWrap.ComputeFingerprint(rootKey);

        Assert.Equal("Yw3NKWbEM2aRElRIu7JbT_QSpJxzLbLIq8G4WBvXEN0", fingerprint);
    }

    #endregion
}
