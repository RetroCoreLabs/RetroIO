//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Sna
{
    /// <summary>
    /// One request RU: its abbreviation, full name, category, code and the page of GA27-3136-5 that
    /// gives its format.
    /// </summary>
    public readonly struct SnaRequestInfo
    {
        /// <summary>
        /// Makes an entry.
        /// </summary>
        /// <param name="name">
        /// The abbreviation, such as ACTPU.
        /// </param>
        /// <param name="fullName">
        /// The full name, such as ACTIVATE PHYSICAL UNIT.
        /// </param>
        /// <param name="category">
        /// The RU category.
        /// </param>
        /// <param name="code">
        /// The request code (one byte) for NC, DFC and SC; the three-byte NS header for FMD NS.
        /// </param>
        /// <param name="page">
        /// The page of GA27-3136-5 with the format.
        /// </param>
        public SnaRequestInfo(string name, string fullName, SnaRuCategory category, uint code, string page)
        {
            Name = name;
            FullName = fullName;
            Category = category;
            Code = code;
            Page = page;
        }

        /// <summary>
        /// Gets the abbreviation.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the full name.
        /// </summary>
        public string FullName { get; }

        /// <summary>
        /// Gets the category.
        /// </summary>
        public SnaRuCategory Category { get; }

        /// <summary>
        /// Gets the request code, or the NS header (24 bits) for FMD NS.
        /// </summary>
        public uint Code { get; }

        /// <summary>
        /// Gets the page of GA27-3136-5 with the format.
        /// </summary>
        public string Page { get; }

        /// <summary>
        /// Gets the bytes of the code: 3 for an NS header, else 1.
        /// </summary>
        public int CodeLength => Category == SnaRuCategory.FunctionManagementData ? 3 : 1;

        /// <summary>
        /// The entry in plain words.
        /// </summary>
        /// <returns>
        /// For example "ACTPU (ACTIVATE PHYSICAL UNIT)".
        /// </returns>
        public override string ToString() => Name + " (" + FullName + ")";
    }

    /// <summary>
    /// The request codes of every request RU in GA27-3136-5 chapter 4: the DFC, NC and SC request
    /// codes (page 4-13) and the FMD NS headers (pages 4-10 to 4-12).
    /// </summary>
    /// <remarks>
    /// <para>"Within DFC, NC, SC, or any specific FMD NS category, the request code is unique.
    /// However, ... a given code (for example, X'05') can represent different requests in separate
    /// categories" (page 4-10). So the category from the request header is needed to name a code:
    /// X'0D' is ACTLU in SC and NC-ACTVR in NC; X'C0' is CRV in SC and SHUTD in DFC.</para>
    /// <para>A positive response RU starts with the same code (or NS header) as its request
    /// (page 4-169), so the same table names responses.</para>
    /// </remarks>
    public static class SnaRequestCodes
    {
        private static readonly SnaRequestInfo[] Table =
        {
            // NC (page 4-13).
            new SnaRequestInfo("NC-IPL-FINAL", "NC IPL FINAL", SnaRuCategory.NetworkControl, 0x02, "4-109"),
            new SnaRequestInfo("NC-IPL-INIT", "NC IPL INITIAL", SnaRuCategory.NetworkControl, 0x03, "4-109"),
            new SnaRequestInfo("NC-IPL-TEXT", "NC IPL TEXT", SnaRuCategory.NetworkControl, 0x04, "4-109"),
            new SnaRequestInfo("LSA", "LOST SUBAREA", SnaRuCategory.NetworkControl, 0x05, "4-96"),
            new SnaRequestInfo("NC-ER-INOP", "EXPLICIT ROUTE INOPERATIVE", SnaRuCategory.NetworkControl, 0x06, "4-104"),
            new SnaRequestInfo("NC-ER-TEST", "EXPLICIT ROUTE TEST", SnaRuCategory.NetworkControl, 0x09, "4-106"),
            new SnaRequestInfo("NC-ER-TEST-REPLY", "EXPLICIT ROUTE TEST REPLY", SnaRuCategory.NetworkControl, 0x0A, "4-107"),
            new SnaRequestInfo("NC-ER-ACT", "EXPLICIT ROUTE ACTIVATE", SnaRuCategory.NetworkControl, 0x0B, "4-101"),
            new SnaRequestInfo("NC-ER-ACT-REPLY", "EXPLICIT ROUTE ACTIVATE REPLY", SnaRuCategory.NetworkControl, 0x0C, "4-102"),
            new SnaRequestInfo("NC-ACTVR", "ACTIVATE VIRTUAL ROUTE", SnaRuCategory.NetworkControl, 0x0D, "4-100"),
            new SnaRequestInfo("NC-DACTVR", "DEACTIVATE VIRTUAL ROUTE", SnaRuCategory.NetworkControl, 0x0E, "4-101"),
            new SnaRequestInfo("NC-ER-OP", "EXPLICIT ROUTE OPERATIVE", SnaRuCategory.NetworkControl, 0x0F, "4-105"),
            new SnaRequestInfo("NC-IPL-ABORT", "NC IPL ABORT", SnaRuCategory.NetworkControl, 0x46, "4-109"),

            // SC (page 4-13).
            new SnaRequestInfo("ACTLU", "ACTIVATE LOGICAL UNIT", SnaRuCategory.SessionControl, 0x0D, "4-16"),
            new SnaRequestInfo("DACTLU", "DEACTIVATE LOGICAL UNIT", SnaRuCategory.SessionControl, 0x0E, "4-60"),
            new SnaRequestInfo("ACTPU", "ACTIVATE PHYSICAL UNIT", SnaRuCategory.SessionControl, 0x11, "4-16"),
            new SnaRequestInfo("DACTPU", "DEACTIVATE PHYSICAL UNIT", SnaRuCategory.SessionControl, 0x12, "4-61"),
            new SnaRequestInfo("ACTCDRM", "ACTIVATE CROSS-DOMAIN RESOURCE MANAGER", SnaRuCategory.SessionControl, 0x14, "4-14"),
            new SnaRequestInfo("DACTCDRM", "DEACTIVATE CROSS-DOMAIN RESOURCE MANAGER", SnaRuCategory.SessionControl, 0x15, "4-58"),
            new SnaRequestInfo("BIND", "BIND SESSION", SnaRuCategory.SessionControl, 0x31, "4-19"),
            new SnaRequestInfo("UNBIND", "UNBIND SESSION", SnaRuCategory.SessionControl, 0x32, "4-163"),
            new SnaRequestInfo("SDT", "START DATA TRAFFIC", SnaRuCategory.SessionControl, 0xA0, "4-145"),
            new SnaRequestInfo("CLEAR", "CLEAR", SnaRuCategory.SessionControl, 0xA1, "4-53"),
            new SnaRequestInfo("STSN", "SET AND TEST SEQUENCE NUMBERS", SnaRuCategory.SessionControl, 0xA2, "4-149"),
            new SnaRequestInfo("RQR", "REQUEST RECOVERY", SnaRuCategory.SessionControl, 0xA3, "4-145"),
            new SnaRequestInfo("CRV", "CRYPTOGRAPHY VERIFICATION", SnaRuCategory.SessionControl, 0xC0, "4-56"),

            // DFC (page 4-13).
            new SnaRequestInfo("LUSTAT", "LOGICAL UNIT STATUS", SnaRuCategory.DataFlowControl, 0x04, "4-97"),
            new SnaRequestInfo("RTR", "READY TO RECEIVE", SnaRuCategory.DataFlowControl, 0x05, "4-145"),
            new SnaRequestInfo("BIS", "BRACKET INITIATION STOPPED", SnaRuCategory.DataFlowControl, 0x70, "4-29"),
            new SnaRequestInfo("SBI", "STOP BRACKET INITIATION", SnaRuCategory.DataFlowControl, 0x71, "4-145"),
            new SnaRequestInfo("QEC", "QUIESCE AT END OF CHAIN", SnaRuCategory.DataFlowControl, 0x80, "4-119"),
            new SnaRequestInfo("QC", "QUIESCE COMPLETE", SnaRuCategory.DataFlowControl, 0x81, "4-119"),
            new SnaRequestInfo("RELQ", "RELEASE QUIESCE", SnaRuCategory.DataFlowControl, 0x82, "4-136"),
            new SnaRequestInfo("CANCEL", "CANCEL", SnaRuCategory.DataFlowControl, 0x83, "4-29"),
            new SnaRequestInfo("CHASE", "CHASE", SnaRuCategory.DataFlowControl, 0x84, "4-47"),
            new SnaRequestInfo("SHUTD", "SHUTDOWN", SnaRuCategory.DataFlowControl, 0xC0, "4-149"),
            new SnaRequestInfo("SHUTC", "SHUTDOWN COMPLETE", SnaRuCategory.DataFlowControl, 0xC1, "4-148"),
            new SnaRequestInfo("RSHUTD", "REQUEST SHUTDOWN", SnaRuCategory.DataFlowControl, 0xC2, "4-145"),
            new SnaRequestInfo("BID", "BID", SnaRuCategory.DataFlowControl, 0xC8, "4-18"),
            new SnaRequestInfo("SIG", "SIGNAL", SnaRuCategory.DataFlowControl, 0xC9, "4-149"),

            // FMD NS headers (pages 4-10 to 4-12).
            new SnaRequestInfo("CONTACT", "CONTACT", SnaRuCategory.FunctionManagementData, 0x010201, "4-54"),
            new SnaRequestInfo("DISCONTACT", "DISCONTACT", SnaRuCategory.FunctionManagementData, 0x010202, "4-65"),
            new SnaRequestInfo("IPLINIT", "IPL INITIAL", SnaRuCategory.FunctionManagementData, 0x010203, "4-94"),
            new SnaRequestInfo("IPLTEXT", "IPL TEXT", SnaRuCategory.FunctionManagementData, 0x010204, "4-95"),
            new SnaRequestInfo("IPLFINAL", "IPL FINAL", SnaRuCategory.FunctionManagementData, 0x010205, "4-94"),
            new SnaRequestInfo("DUMPINIT", "DUMP INITIAL", SnaRuCategory.FunctionManagementData, 0x010206, "4-66"),
            new SnaRequestInfo("DUMPTEXT", "DUMP TEXT", SnaRuCategory.FunctionManagementData, 0x010207, "4-66"),
            new SnaRequestInfo("DUMPFINAL", "DUMP FINAL", SnaRuCategory.FunctionManagementData, 0x010208, "4-66"),
            new SnaRequestInfo("RPO", "REMOTE POWER OFF", SnaRuCategory.FunctionManagementData, 0x010209, "4-144"),
            new SnaRequestInfo("ACTLINK", "ACTIVATE LINK", SnaRuCategory.FunctionManagementData, 0x01020A, "4-15"),
            new SnaRequestInfo("DACTLINK", "DEACTIVATE LINK", SnaRuCategory.FunctionManagementData, 0x01020B, "4-60"),
            new SnaRequestInfo("CONNOUT", "CONNECT OUT", SnaRuCategory.FunctionManagementData, 0x01020E, "4-53"),
            new SnaRequestInfo("ABCONN", "ABANDON CONNECTION", SnaRuCategory.FunctionManagementData, 0x01020F, "4-14"),
            new SnaRequestInfo("SETCV", "SET CONTROL VECTOR (NS(c))", SnaRuCategory.FunctionManagementData, 0x010211, "4-147"),
            new SnaRequestInfo("ESLOW", "ENTERING SLOWDOWN", SnaRuCategory.FunctionManagementData, 0x010214, "4-70"),
            new SnaRequestInfo("EXSLOW", "EXITING SLOWDOWN", SnaRuCategory.FunctionManagementData, 0x010215, "4-71"),
            new SnaRequestInfo("ACTCONNIN", "ACTIVATE CONNECT IN", SnaRuCategory.FunctionManagementData, 0x010216, "4-15"),
            new SnaRequestInfo("DACTCONNIN", "DEACTIVATE CONNECT IN", SnaRuCategory.FunctionManagementData, 0x010217, "4-59"),
            new SnaRequestInfo("ABCONNOUT", "ABANDON CONNECT OUT", SnaRuCategory.FunctionManagementData, 0x010218, "4-14"),
            new SnaRequestInfo("ANA", "ASSIGN NETWORK ADDRESS", SnaRuCategory.FunctionManagementData, 0x010219, "4-18"),
            new SnaRequestInfo("FNA", "FREE NETWORK ADDRESSES", SnaRuCategory.FunctionManagementData, 0x01021A, "4-71"),
            new SnaRequestInfo("REQDISCONT", "REQUEST DISCONTACT", SnaRuCategory.FunctionManagementData, 0x01021B, "4-137"),
            new SnaRequestInfo("CONTACTED", "CONTACTED", SnaRuCategory.FunctionManagementData, 0x010280, "4-54"),
            new SnaRequestInfo("INOP", "INOPERATIVE", SnaRuCategory.FunctionManagementData, 0x010281, "4-92"),
            new SnaRequestInfo("REQCONT", "REQUEST CONTACT", SnaRuCategory.FunctionManagementData, 0x010284, "4-137"),
            new SnaRequestInfo("NS-LSA", "NS LOST SUBAREA", SnaRuCategory.FunctionManagementData, 0x010285, "4-115"),
            new SnaRequestInfo("EXECTEST", "EXECUTE TEST", SnaRuCategory.FunctionManagementData, 0x010301, "4-70"),
            new SnaRequestInfo("ACTTRACE", "ACTIVATE TRACE", SnaRuCategory.FunctionManagementData, 0x010302, "4-17"),
            new SnaRequestInfo("DACTTRACE", "DEACTIVATE TRACE", SnaRuCategory.FunctionManagementData, 0x010303, "4-62"),
            new SnaRequestInfo("SETCV", "SET CONTROL VECTOR (NS(ma))", SnaRuCategory.FunctionManagementData, 0x010311, "4-148"),
            new SnaRequestInfo("DISPSTOR", "DISPLAY STORAGE", SnaRuCategory.FunctionManagementData, 0x010331, "4-65"),
            new SnaRequestInfo("RECSTOR", "RECORD STORAGE", SnaRuCategory.FunctionManagementData, 0x010334, "4-132"),
            new SnaRequestInfo("REQTEST", "REQUEST TEST PROCEDURE", SnaRuCategory.FunctionManagementData, 0x010380, "4-141"),
            new SnaRequestInfo("RECMS", "RECORD MAINTENANCE STATISTICS", SnaRuCategory.FunctionManagementData, 0x010381, "4-132"),
            new SnaRequestInfo("RECTD", "RECORD TEST DATA", SnaRuCategory.FunctionManagementData, 0x010382, "4-133"),
            new SnaRequestInfo("RECTRD", "RECORD TRACE DATA", SnaRuCategory.FunctionManagementData, 0x010383, "4-136"),
            new SnaRequestInfo("NSPE", "NS PROCEDURE ERROR", SnaRuCategory.FunctionManagementData, 0x010604, "4-116"),
            new SnaRequestInfo("INIT-SELF", "INITIATE-SELF (format 0)", SnaRuCategory.FunctionManagementData, 0x010681, "4-86"),
            new SnaRequestInfo("TERM-SELF", "TERMINATE-SELF (format 0)", SnaRuCategory.FunctionManagementData, 0x010683, "4-156"),
            new SnaRequestInfo("RNAA", "REQUEST NETWORK ADDRESS ASSIGNMENT", SnaRuCategory.FunctionManagementData, 0x410210, "4-142"),
            new SnaRequestInfo("DELETENR", "DELETE NETWORK RESOURCE", SnaRuCategory.FunctionManagementData, 0x41021C, "4-63"),
            new SnaRequestInfo("ER-INOP", "EXPLICIT ROUTE INOPERATIVE", SnaRuCategory.FunctionManagementData, 0x41021D, "4-67"),
            new SnaRequestInfo("ADDLINK", "ADD LINK", SnaRuCategory.FunctionManagementData, 0x41021E, "4-17"),
            new SnaRequestInfo("ADDLINKSTA", "ADD LINK STATION", SnaRuCategory.FunctionManagementData, 0x410221, "4-17"),
            new SnaRequestInfo("VR-INOP", "VIRTUAL ROUTE INOPERATIVE", SnaRuCategory.FunctionManagementData, 0x410223, "4-165"),
            new SnaRequestInfo("INITPROC", "INITIATE PROCEDURE", SnaRuCategory.FunctionManagementData, 0x410235, "4-85"),
            new SnaRequestInfo("PROCSTAT", "PROCEDURE STATUS", SnaRuCategory.FunctionManagementData, 0x410236, "4-118"),
            new SnaRequestInfo("LDREQD", "LOAD REQUIRED", SnaRuCategory.FunctionManagementData, 0x410237, "4-96"),
            new SnaRequestInfo("REQACTLU", "REQUEST ACTIVATE LOGICAL UNIT", SnaRuCategory.FunctionManagementData, 0x410240, "4-136"),
            new SnaRequestInfo("NS-IPL-INIT", "NS IPL INITIAL", SnaRuCategory.FunctionManagementData, 0x410243, "4-115"),
            new SnaRequestInfo("NS-IPL-TEXT", "NS IPL TEXT", SnaRuCategory.FunctionManagementData, 0x410244, "4-115"),
            new SnaRequestInfo("NS-IPL-FINAL", "NS IPL FINAL", SnaRuCategory.FunctionManagementData, 0x410245, "4-115"),
            new SnaRequestInfo("NS-IPL-ABORT", "NS IPL ABORT", SnaRuCategory.FunctionManagementData, 0x410246, "4-115"),
            new SnaRequestInfo("REQFNA", "REQUEST FREE NETWORK ADDRESS", SnaRuCategory.FunctionManagementData, 0x410286, "4-138"),
            new SnaRequestInfo("LCP", "LOST CONTROL POINT", SnaRuCategory.FunctionManagementData, 0x410287, "4-95"),
            new SnaRequestInfo("REQMS", "REQUEST MAINTENANCE STATISTICS", SnaRuCategory.FunctionManagementData, 0x410304, "4-139"),
            new SnaRequestInfo("TESTMODE", "TEST MODE", SnaRuCategory.FunctionManagementData, 0x410305, "4-161"),
            new SnaRequestInfo("ROUTE-TEST", "ROUTE TEST", SnaRuCategory.FunctionManagementData, 0x410306, "4-143"),
            new SnaRequestInfo("RECFMS", "RECORD FORMATTED MAINTENANCE STATISTICS", SnaRuCategory.FunctionManagementData, 0x410384, "4-119"),
            new SnaRequestInfo("RECTR", "RECORD TEST RESULTS", SnaRuCategory.FunctionManagementData, 0x410385, "4-133"),
            new SnaRequestInfo("ER-TESTED", "EXPLICIT ROUTE TESTED", SnaRuCategory.FunctionManagementData, 0x410386, "4-68"),
            new SnaRequestInfo("NMVT", "NETWORK MANAGEMENT VECTOR TRANSPORT", SnaRuCategory.FunctionManagementData, 0x41038D, "4-109.2"),
            new SnaRequestInfo("REQECHO", "REQUEST ECHO TEST", SnaRuCategory.FunctionManagementData, 0x810387, "4-137"),
            new SnaRequestInfo("ECHOTEST", "ECHO TEST", SnaRuCategory.FunctionManagementData, 0x810389, "4-67"),
            new SnaRequestInfo("CINIT", "CONTROL INITIATE", SnaRuCategory.FunctionManagementData, 0x810601, "4-47"),
            new SnaRequestInfo("CTERM", "CONTROL TERMINATE", SnaRuCategory.FunctionManagementData, 0x810602, "4-56"),
            new SnaRequestInfo("NOTIFY", "NOTIFY", SnaRuCategory.FunctionManagementData, 0x810620, "4-110"),
            new SnaRequestInfo("CLEANUP", "CLEAN UP SESSION", SnaRuCategory.FunctionManagementData, 0x810629, "4-52"),
            new SnaRequestInfo("INIT-OTHER", "INITIATE OTHER", SnaRuCategory.FunctionManagementData, 0x810680, "4-73"),
            new SnaRequestInfo("INIT-SELF", "INITIATE-SELF (format 1)", SnaRuCategory.FunctionManagementData, 0x810681, "4-88"),
            new SnaRequestInfo("TERM-OTHER", "TERMINATE-OTHER", SnaRuCategory.FunctionManagementData, 0x810682, "4-151"),
            new SnaRequestInfo("TERM-SELF", "TERMINATE-SELF (format 1)", SnaRuCategory.FunctionManagementData, 0x810683, "4-158"),
            new SnaRequestInfo("BINDF", "BIND FAILURE", SnaRuCategory.FunctionManagementData, 0x810685, "4-28"),
            new SnaRequestInfo("SESSST", "SESSION STARTED", SnaRuCategory.FunctionManagementData, 0x810686, "4-147"),
            new SnaRequestInfo("UNBINDF", "UNBIND FAILURE", SnaRuCategory.FunctionManagementData, 0x810687, "4-165"),
            new SnaRequestInfo("SESSEND", "SESSION ENDED", SnaRuCategory.FunctionManagementData, 0x810688, "4-145"),
            new SnaRequestInfo("FORWARD", "FORWARD", SnaRuCategory.FunctionManagementData, 0x810810, "4-72"),
            new SnaRequestInfo("DELIVER", "DELIVER", SnaRuCategory.FunctionManagementData, 0x810812, "4-63"),
            new SnaRequestInfo("NOTIFY", "NOTIFY (SSCP to SSCP)", SnaRuCategory.FunctionManagementData, 0x818620, "4-110"),
            new SnaRequestInfo("DSRLST", "DIRECT SEARCH LIST", SnaRuCategory.FunctionManagementData, 0x818627, "4-66"),
            new SnaRequestInfo("INIT-OTHER-CD", "INITIATE-OTHER CROSS-DOMAIN", SnaRuCategory.FunctionManagementData, 0x818640, "4-79"),
            new SnaRequestInfo("CDINIT", "CROSS-DOMAIN INITIATE", SnaRuCategory.FunctionManagementData, 0x818641, "4-31"),
            new SnaRequestInfo("TERM-OTHER-CD", "TERMINATE-OTHER CROSS-DOMAIN", SnaRuCategory.FunctionManagementData, 0x818642, "4-154"),
            new SnaRequestInfo("CDTERM", "CROSS-DOMAIN TERMINATE", SnaRuCategory.FunctionManagementData, 0x818643, "4-44"),
            new SnaRequestInfo("CDSESSSF", "CROSS-DOMAIN SESSION SETUP FAILURE", SnaRuCategory.FunctionManagementData, 0x818645, "4-40"),
            new SnaRequestInfo("CDSESSST", "CROSS-DOMAIN SESSION STARTED", SnaRuCategory.FunctionManagementData, 0x818646, "4-41"),
            new SnaRequestInfo("CDSESSTF", "CROSS-DOMAIN SESSION TAKEDOWN FAILURE", SnaRuCategory.FunctionManagementData, 0x818647, "4-41"),
            new SnaRequestInfo("CDSESSEND", "CROSS-DOMAIN SESSION ENDED", SnaRuCategory.FunctionManagementData, 0x818648, "4-37"),
            new SnaRequestInfo("CDTAKED", "CROSS-DOMAIN TAKEDOWN", SnaRuCategory.FunctionManagementData, 0x818649, "4-42"),
            new SnaRequestInfo("CDTAKEDC", "CROSS-DOMAIN TAKEDOWN COMPLETE", SnaRuCategory.FunctionManagementData, 0x81864A, "4-44"),
            new SnaRequestInfo("CDCINIT", "CROSS-DOMAIN CONTROL INITIATE", SnaRuCategory.FunctionManagementData, 0x81864B, "4-29"),
        };

        /// <summary>
        /// Gets every entry, for listing.
        /// </summary>
        public static ReadOnlySpan<SnaRequestInfo> All => Table;

        /// <summary>
        /// Names a request (or positive response) RU.
        /// </summary>
        /// <param name="category">
        /// The category from the request/response header.
        /// </param>
        /// <param name="ru">
        /// The RU; for FMD its first three bytes are the NS header.
        /// </param>
        /// <param name="info">
        /// The entry.
        /// </param>
        /// <returns>
        /// False when the RU is empty, or the code is not in the table for that category.
        /// </returns>
        public static bool TryLookup(SnaRuCategory category, ReadOnlySpan<byte> ru, out SnaRequestInfo info)
        {
            info = default;
            if (category == SnaRuCategory.FunctionManagementData)
            {
                if (ru.Length < 3) return false;
                return TryLookup(category, (uint)((ru[0] << 16) | (ru[1] << 8) | ru[2]), out info);
            }

            if (ru.Length < 1) return false;
            return TryLookup(category, ru[0], out info);
        }

        /// <summary>
        /// Names a request code (or NS header) in a category.
        /// </summary>
        /// <param name="category">
        /// The category.
        /// </param>
        /// <param name="code">
        /// The one-byte code, or the 24-bit NS header for FMD.
        /// </param>
        /// <param name="info">
        /// The entry.
        /// </param>
        /// <returns>
        /// False when not in the table.
        /// </returns>
        public static bool TryLookup(SnaRuCategory category, uint code, out SnaRequestInfo info)
        {
            for (int i = 0; i < Table.Length; i++)
            {
                if (Table[i].Category == category && Table[i].Code == code)
                {
                    info = Table[i];
                    return true;
                }
            }

            info = default;
            return false;
        }

        /// <summary>
        /// Finds an entry by abbreviation and category (the first one, for names used twice such as INIT-SELF).
        /// </summary>
        /// <param name="name">
        /// The abbreviation.
        /// </param>
        /// <param name="info">
        /// The entry.
        /// </param>
        /// <returns>
        /// False when not in the table.
        /// </returns>
        public static bool TryFind(string name, out SnaRequestInfo info)
        {
            for (int i = 0; i < Table.Length; i++)
            {
                if (string.Equals(Table[i].Name, name, StringComparison.Ordinal))
                {
                    info = Table[i];
                    return true;
                }
            }

            info = default;
            return false;
        }
    }
}
