// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Xunit;

namespace NCode.Identity.Mail.Tests;

public class MailDeliveryJobTests
{
    #region ToString Tests

    [Fact]
    public void ToString_PrintsTheModelNameAndLeavesOutTheModel()
    {
        var model = JsonSerializer.SerializeToElement(
            new { To = "user@example.com", Code = 123456 },
            MailDeliveryJob.ModelJsonOptions
        );
        var job = new MailDeliveryJob("local-account-code", model);

        var printed = job.ToString();

        Assert.Equal("MailDeliveryJob { ModelName = local-account-code }", printed);
    }

    #endregion
}
