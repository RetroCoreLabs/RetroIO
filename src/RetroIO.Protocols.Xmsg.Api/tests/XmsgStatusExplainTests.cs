//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Api.Tests
{
    /// <summary>
    /// C7 (Ronny, 2026-12-12): a local XMSG send error, such as XERNA, is shown in words in the COSMOS client, not as a
    /// bare number (audit row 39).
    /// </summary>
    public sealed class XmsgStatusExplainTests
    {
        [Fact]
        public void AnErrorStatus_IsItsNameNumberAndNdsWords()
        {
            Assert.Equal("XERNA (-25): Remote system not available", XmsgStatus.Failure(XmsgError.XERNA).Explain());
            Assert.Equal("OK (1)", XmsgStatus.Completed.Explain());
        }
    }
}
