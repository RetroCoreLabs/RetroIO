//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Tests
{
    /// <summary>
    /// Every XMSG and XROUT error has ND's words (XmsgCodeText, made by eng/gen-xmsg-code-text.py from
    /// xmsg-constants.json), so no message falls back to a bare code name.
    /// </summary>
    public sealed class XmsgCodeTextTests
    {
        [Fact]
        public void EveryErrorHasWords()
        {
            XmsgError[] xmsg = Enum.GetValues<XmsgError>();
            for (int i = 0; i < xmsg.Length; i++)
            {
                if (xmsg[i] == XmsgError.XKXXX)
                {
                    continue;
                }

                Assert.NotEqual("not in ND's XMSG table", XmsgCodeText.Describe(xmsg[i]));
            }

            XroutError[] xrout = Enum.GetValues<XroutError>();
            for (int i = 0; i < xrout.Length; i++)
            {
                if (xrout[i] == XroutError.XRXXX)
                {
                    continue;
                }

                Assert.NotEqual("not in ND's XROUT table", XmsgCodeText.Describe(xrout[i]));
            }

            Assert.Equal("XRBUS (30): Service points busy", XmsgCodeText.Explain(XroutError.XRBUS));
            Assert.Equal("XERNA (-25): Remote system not available", XmsgCodeText.Explain(XmsgError.XERNA));
        }
    }
}
