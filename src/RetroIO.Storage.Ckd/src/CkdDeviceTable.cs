//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Ckd
{
    /// <summary>
    /// The IBM count-key-data disk models this package knows, and lookups by name and type.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Sources. Every row carries its source in <see cref="CkdDeviceGeometry.Source"/>, and the
    /// comment beside each row names the IBM document and page for each figure. Documents used
    /// (all read from the scanned page, bitsavers.org pdf/ibm unless stated):
    /// </para>
    /// <list type="bullet">
    ///   <item><description>X20-1705-1, IBM 2311 Capacity and Storage Time card (dasd/2311).</description></item>
    ///   <item><description>A26-3599-4, IBM 2314/2844 Component Description, Sep 1969 (dasd/2314).</description></item>
    ///   <item><description>GC20-1649-10, Introduction to IBM Direct-Access Storage Devices and Organization
    ///   Methods, 1978 (dasd): Figure 2.7 "DASD tracks" (page 2-6), pages 2-10/2-11 (3330-11, 3340, 3350),
    ///   Figure 3.7 "Track capacity formulas" (pdf page 50, max R1 capacity).</description></item>
    ///   <item><description>GX20-1983-0, IBM 3350 Reference Summary, Jan 1977 (dasd/3350).</description></item>
    ///   <item><description>GA26-1664-3, IBM 3380 Description and User's Guide, Dec 1984 (dasd/3380):
    ///   Figure 15 and Figure 16 "Comparison of Characteristics of Different IBM Disk Storage Types", page 20.</description></item>
    ///   <item><description>GC35-0033-13, Device Support Facilities User's Guide and Reference Rel 10, Jul 1988
    ///   (dasd): Figure 19 "Table of Maximum VTOC and VTOC Index Sizes", page 307 (primary cylinders,
    ///   alternate cylinders, tracks per cylinder). GC35-0033-16 (Rel 13, Mar 1991, 370/DSF) Figure 25,
    ///   page 348, repeats it and adds the 3390-1 and 3390-2.</description></item>
    ///   <item><description>GX26-4577-0, IBM 3390 Reference Summary, Jun 1989 (dasd/3390): device
    ///   comparison table, pdf page 8 (3380 and 3390-1/-2 bytes per track, cylinders, tracks per cylinder).</description></item>
    ///   <item><description>IBM VM/VSE Technical Conference 2000, session G10 "Planning and Implementation
    ///   for the Multiprise 3000" (public.dhe.ibm.com/s390/zos/vse/pdf3/techconf2000/G10.pdf), pdf page 29:
    ///   logical volume sizes 3390-1/2/3/9 = 1,113 / 2,226 / 3,339 / 10,017 cylinders.</description></item>
    ///   <item><description>IBM z/VM web page "IBM 3390 DASD Model Numbers" (A. Altmark,
    ///   ibm.com/support/pages/zvm/devpages/altmarka/eckdmodl.html): 3390 model bytes 02/06/0A/0C for
    ///   models 1/2/3/9, model 9 = 10017 cylinders.</description></item>
    /// </list>
    /// <para>
    /// Changed after the check (2026-12-02): the alternate cylinder counts of the 3375 (was 3), 3380-E
    /// (was 2) and 3380-K (was 3) are 1 in GC35-0033-13 Figure 19 page 307 and GC35-0033-16 Figure 25
    /// page 348. All cylinder, head and bytes-per-track figures that IBM gives agreed with the old table.
    /// Not checked against IBM: the model bytes and control units except the 3390 model bytes (from the
    /// image format's table), the 2311 alternates, the 3390-3 and 3390-9 alternates, and the 3390-3/-9
    /// bytes per track (the 1989 3390 card covers models 1 and 2 only; the value is kept the same).
    /// The table holds no record-overhead constants, so there were none to check.
    /// </para>
    /// <para>
    /// Lookup by type only (<see cref="FindByType"/>) gives the first, smallest model of that type.
    /// An image can hold more cylinders than its base model; <see cref="CkdImage.Cylinders"/> is
    /// always taken from the image itself.
    /// </para>
    /// </remarks>
    public static class CkdDeviceTable
    {
        private const string Src2311 = "IBM X20-1705-1 2311 capacity card; alternates not checked against IBM";
        private const string Src2314 = "IBM A26-3599-4 page 3; GC20-1649-10 Figure 2.7 page 2-6";
        private const string Src3330 = "IBM GC20-1649-10 Figure 2.7 page 2-6, pages 2-10/2-11, Figure 3.7; GC35-0033-13 Figure 19 page 307";
        private const string Src3340 = "IBM GC20-1649-10 Figure 2.7 page 2-6, Figure 3.7; GC35-0033-13 Figure 19 page 307";
        private const string Ibm3350Card = "IBM GX20-1983-0 3350 Reference Summary, Jan 1977; GC20-1649-10 Figure 3.7; GC35-0033-13 Figure 19 page 307";
        private const string Src3375 = "IBM GA26-1664-3 Figure 16 page 20; GC35-0033-13 Figure 19 page 307";
        private const string Src3380 = "IBM GX26-4577-0 pdf page 8; GA26-1664-3 Figures 15/16 page 20; GC35-0033-13 Figure 19 page 307";
        private const string Src3390 = "IBM GX26-4577-0 pdf page 8; GC35-0033-16 Figure 25 page 348";
        private const string Src3390Big = "IBM VM/VSE Tech Conf 2000 G10 pdf page 29 (cylinders); bytes per track and alternates not checked against IBM";

        private static readonly CkdDeviceGeometry[] Devices =
        {
            // name, type, model byte, cylinders, alternates, heads, max R1 data, control unit
            // 2311: 3625 bytes/track and 10 tracks/cylinder from X20-1705-1 (one record per track = 10 per cylinder,
            // 2000 per module, so 200 cylinders). Alternates (3) not checked against IBM: no IBM page found that gives them.
            new CkdDeviceGeometry("2311",    0x2311, 0x00,  200, 3, 10,  3625, "2841", Src2311),
            // 2314: 200 cylinders + 3 alternates (cylinders 200-202) and 7294 bytes/track: A26-3599-4 page 3 and
            // Figure 2; 20 tracks/cylinder: GC20-1649-10 Figure 2.7 page 2-6; 7294 also on GX20-1710-2 card.
            new CkdDeviceGeometry("2314",    0x2314, 0x00,  200, 3, 20,  7294, "2314", Src2314),
            // 3330: 404 + 7, 19 tracks, 13030: GC20-1649-10 Figure 2.7 page 2-6 and Figure 3.7; GC35-0033-13 Figure 19 page 307.
            new CkdDeviceGeometry("3330",    0x3330, 0x01,  404, 7, 19, 13030, "3830", Src3330),
            // 3330-11: 808 + 7, 19 tracks, same 13030: GC20-1649-10 page 2-11; GC35-0033-13 Figure 19 page 307.
            new CkdDeviceGeometry("3330-11", 0x3330, 0x11,  808, 7, 19, 13030, "3830", Src3330),
            // 3340-35: 348 + 1, 12 tracks, 8368: GC20-1649-10 Figure 2.7 page 2-6 and Figure 3.7; GC35-0033-13 Figure 19 page 307.
            new CkdDeviceGeometry("3340-35", 0x3340, 0x01,  348, 1, 12,  8368, "3830", Src3340),
            // 3340-70: 696 + 2, 12 tracks, 8368: same pages as the 3340-35.
            new CkdDeviceGeometry("3340-70", 0x3340, 0x02,  696, 2, 12,  8368, "3830", Src3340),
            // 3350: 555 + 5, 30 tracks, 19069: GX20-1983-0; GC20-1649-10 Figure 3.7 (19,069; Figure 2.7 misprints 19,096);
            // GC35-0033-13 Figure 19 page 307; GA26-1664-3 Figure 16 page 20.
            new CkdDeviceGeometry("3350",    0x3350, 0x00,  555, 5, 30, 19069, "3830", Ibm3350Card),
            // 3375: 959 cylinders, 12 tracks, 35616: GA26-1664-3 Figure 16 page 20. 1 alternate: GC35-0033-13 Figure 19
            // page 307 (CHANGED from 3).
            new CkdDeviceGeometry("3375",    0x3375, 0x02,  959, 1, 12, 35616, "3880", Src3375),
            // 3380 (A04/AA4/AD4/AJ4): 885 + 1, 15 tracks, 47476: GA26-1664-3 Figure 15 page 20; GX26-4577-0 pdf page 8;
            // GC35-0033-13 Figure 19 page 307.
            new CkdDeviceGeometry("3380",    0x3380, 0x02,  885, 1, 15, 47476, "3880", Src3380),
            // 3380-E: 1770, 15 tracks, 47476: GX26-4577-0 pdf page 8. 1 alternate: GC35-0033-13 Figure 19 page 307 (CHANGED from 2).
            new CkdDeviceGeometry("3380-E",  0x3380, 0x0A, 1770, 1, 15, 47476, "3880", Src3380),
            // 3380-K: 2655, 15 tracks, 47476: GX26-4577-0 pdf page 8. 1 alternate: GC35-0033-13 Figure 19 page 307 (CHANGED from 3).
            new CkdDeviceGeometry("3380-K",  0x3380, 0x1E, 2655, 1, 15, 47476, "3880", Src3380),
            // 3390-1: 1113, 15 tracks, 56664: GX26-4577-0 pdf page 8. 1 alternate: GC35-0033-16 Figure 25 page 348.
            new CkdDeviceGeometry("3390-1",  0x3390, 0x02, 1113, 1, 15, 56664, "3990", Src3390),
            // 3390-2: 2226, 15 tracks, 56664: GX26-4577-0 pdf page 8. 1 alternate: GC35-0033-16 Figure 25 page 348.
            new CkdDeviceGeometry("3390-2",  0x3390, 0x06, 2226, 1, 15, 56664, "3990", Src3390),
            // 3390-3: 3339 cylinders: G10 pdf page 29; model byte 0A: z/VM "3390 DASD Model Numbers" page.
            // 15 tracks and 56664 not checked against IBM for this model: the 1989 card covers models 1 and 2 only.
            // Alternate (1) not checked against IBM: no IBM page found.
            new CkdDeviceGeometry("3390-3",  0x3390, 0x0A, 3339, 1, 15, 56664, "3990", Src3390Big),
            // 3390-9: 10017 cylinders: G10 pdf page 29 and the z/VM model numbers page (model byte 0C).
            // 15 tracks, 56664 and 3 alternates not checked against IBM for this model: no IBM page found.
            new CkdDeviceGeometry("3390-9",  0x3390, 0x0C, 10017, 3, 15, 56664, "3990", Src3390Big),
        };

        /// <summary>Number of models in the table.</summary>
        public static int Count => Devices.Length;

        /// <summary>Gets the model at an index (0..<see cref="Count"/>-1).</summary>
        /// <param name="index">Row index.</param>
        /// <returns>The model.</returns>
        public static CkdDeviceGeometry Get(int index)
        {
            return Devices[index];
        }

        /// <summary>
        /// Finds a model by name. "3390" means the first 3390 model (3390-1), "3330-1" the 3330.
        /// </summary>
        /// <param name="name">Model name, for example "3390-3" or "3350".</param>
        /// <returns>The model.</returns>
        /// <exception cref="NotSupportedException">The name is not in the table.</exception>
        public static CkdDeviceGeometry FindByName(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            for (int i = 0; i < Devices.Length; i++)
            {
                if (string.Equals(Devices[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return Devices[i];
                }
            }
            // A bare type number ("3390") or the "-1" suffix of a first model: the first row of that type.
            string bare = name.EndsWith("-1", StringComparison.Ordinal) ? name.Substring(0, name.Length - 2) : name;
            if (ushort.TryParse(bare, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ushort type))
            {
                for (int i = 0; i < Devices.Length; i++)
                {
                    if (Devices[i].DeviceType == type)
                    {
                        return Devices[i];
                    }
                }
            }
            throw new NotSupportedException("CKD device model '" + name + "' is not in the device table. Known: " + KnownNames() + ".");
        }

        /// <summary>Finds the first (smallest) model of a device type.</summary>
        /// <param name="deviceType">Device type, for example 0x3390.</param>
        /// <returns>The model.</returns>
        /// <exception cref="NotSupportedException">The type is not in the table.</exception>
        public static CkdDeviceGeometry FindByType(ushort deviceType)
        {
            for (int i = 0; i < Devices.Length; i++)
            {
                if (Devices[i].DeviceType == deviceType)
                {
                    return Devices[i];
                }
            }
            throw new NotSupportedException("CKD device type " + deviceType.ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + " is not in the device table. Known: " + KnownNames() + ".");
        }

        /// <summary>
        /// Finds the first model whose type has this low byte (the form the image file header stores).
        /// </summary>
        /// <param name="lowByte">Low byte of the device type, for example 0x90.</param>
        /// <returns>The model.</returns>
        /// <exception cref="NotSupportedException">No device in the table has that low byte.</exception>
        public static CkdDeviceGeometry FindByTypeLowByte(byte lowByte)
        {
            for (int i = 0; i < Devices.Length; i++)
            {
                if (Devices[i].DeviceTypeLowByte == lowByte)
                {
                    return Devices[i];
                }
            }
            throw new NotSupportedException("CKD image header names device type byte 0x" + lowByte.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + ", which is not in the device table. Known: " + KnownNames() + ".");
        }

        private static string KnownNames()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < Devices.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(Devices[i].Name);
            }
            return sb.ToString();
        }
    }
}
