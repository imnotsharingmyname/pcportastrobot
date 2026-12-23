using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AstroHybrid.App.Services
{
    /// <summary>
    /// Native 21:9 and 32:9 ultrawide binary patcher for Astro Bot (PPSA21567 01.019.000).
    /// Replaces the old blind all-occurrences float patch with:
    ///   1. Selective Hor+ camera aspect patches (VA 0x8730864 &amp; 0x874ba3c), keeping the 2D pointer/touchpad
    ///      clamp at VA 0x8745280 symmetric (with fallback for pre-01.019.000 executables).
    ///   2. Native VideoOut (VA 0x6b2deb), composition canvas (0x1061056), pause background (0x10613aa),
    ///      PSSR velocity (0x77cdf9b), display float pair (0x873f150), and 64x8-aligned internal render tiers.
    ///   3. 2D UI orthographic width (VA 0x87359b0) scaled to 2 * aspect so 16:9 UI stays centered without stretching.
    ///   4. World map camera limits (VA 0x6fb8b65) measured with the 16:9 view width, so the map follows the ship as in 16:9.
    /// </summary>
    internal static class NativeUltrawidePatcher
    {
        internal const int CurrentPatchVersion = 6;

        // The wide tier that Fixed 1080p locks: 2432x1016 (21:9) or 2304x648 (32:9), the profile's Fixed1080pSize.
        internal const int Fixed1080pTier = 1;

        internal sealed class Profile
        {
            internal readonly int AspectCategory; // 21 or 32
            internal readonly int OutputWidth;
            internal readonly int OutputHeight;
            internal readonly (int Width, int Height)[] Tiers; // 5 dynamic resolution tiers (0..4)
            internal readonly (int Width, int Height) Fixed1080pSize;

            internal float AspectRatio => (float)OutputWidth / OutputHeight;

            internal Profile(int aspectCategory, int outputWidth, int outputHeight,
                (int Width, int Height)[] tiers, (int Width, int Height) fixed1080pSize)
            {
                if (tiers == null || tiers.Length != 5)
                    throw new ArgumentException("Exactly 5 render tiers are required.", nameof(tiers));
                AspectCategory = aspectCategory;
                OutputWidth = outputWidth;
                OutputHeight = outputHeight;
                Tiers = tiers;
                Fixed1080pSize = fixed1080pSize;
            }
        }

        internal static readonly (int Width, int Height)[] Standard16By9Tiers =
        {
            (1920, 1080), (2432, 1368), (2432, 1368), (3328, 1872), (3840, 2160)
        };

        // 21:9 (43:18 = 3440x1440): 64x8-aligned internal tiers keeping low TAA target <= 2432px
        // (matching Game TAA's low-tier history width) and input <= output for DLSS/FSR/XeSS.
        internal static readonly Profile Profile21By9 = new Profile(
            aspectCategory: 21,
            outputWidth: 3440,
            outputHeight: 1440,
            tiers: new[]
            {
                (2176, 912), (2432, 1016), (2432, 1016), (3072, 1288), (3440, 1440)
            },
            fixed1080pSize: (2432, 1016));

        // 32:9 (32:9 = 3840x1080): exact 256x72 blocks (aligned to 64x8) staying within the engine's 3840px
        // render-graph ceiling and 2432px low-TAA ceiling while presenting natively to 32:9 displays (e.g. 5120x1440).
        internal static readonly Profile Profile32By9 = new Profile(
            aspectCategory: 32,
            outputWidth: 3840,
            outputHeight: 1080,
            tiers: new[]
            {
                (2048, 576), (2304, 648), (2304, 648), (3328, 936), (3840, 1080)
            },
            fixed1080pSize: (2304, 648));

        internal static Profile GetProfile(bool superUltrawide) =>
            superUltrawide ? Profile32By9 : Profile21By9;

        internal static Profile? GetProfileForAspect(int aspectRatio) =>
            aspectRatio == 32 ? Profile32By9 : aspectRatio == 21 ? Profile21By9 : null;

        /// <summary>
        /// Computes 64x8-aligned scaled render dimensions for the given aspect category and scale percentage (50..100).
        /// For 16:9, returns the exact 128x72 block multiples identical to RenderResolutionPatcher.Scaled4KRenderSize.
        /// </summary>
        internal static (int Width, int Height) ScaledRenderSize(int aspectRatio, int percent)
        {
            if (percent < 50 || percent > 100)
                throw new InvalidDataException("Set the render scale to a value from 50% to 100%.");

            if (aspectRatio == 16)
            {
                const int blocksAt4K = 30;
                int blocks = (percent * blocksAt4K + 50) / 100;
                return (128 * blocks, 72 * blocks);
            }

            if (aspectRatio == 32)
            {
                // 256 x 72 is the smallest exact 32:9 block aligned to 64 x 8; 15 blocks = 3840 x 1080.
                const int blocksAt32 = 15;
                int blocks = (percent * blocksAt32 + 50) / 100;
                return (256 * blocks, 72 * blocks);
            }

            if (aspectRatio == 21)
            {
                if (percent == 100)
                    return (Profile21By9.OutputWidth, Profile21By9.OutputHeight);
                int rawW = (Profile21By9.OutputWidth * percent + 50) / 100;
                int rawH = (Profile21By9.OutputHeight * percent + 50) / 100;
                int alignedW = Math.Max(64, ((rawW + 32) / 64) * 64);
                int alignedH = Math.Max(8, ((rawH + 4) / 8) * 8);
                return (alignedW, alignedH);
            }

            throw new ArgumentOutOfRangeException(nameof(aspectRatio), $"Unsupported aspect category: {aspectRatio}");
        }

        // Contextual 24-byte signatures for PPSA21567 01.019.000 camera aspect constants (offset +12 is 398EE33F = 16/9).
        private static readonly byte[] CamDefaultAspectSig = ParseHex("FFFF7FFFFFFF7F7F00000000398EE33F0000000000000000");
        private static readonly byte[] CamProjectionAspectSig = ParseHex("A5AA2A3D0090043E0000404B398EE33F3333333FCDCCCC3E");
        private static readonly byte[] LegacyAspectBytes = ParseHex("398EE33F");

        // Native output / composition / PSSR / TAA / UI signatures (01.019.000, each verified count == 1).
        private static readonly byte[] VideoOutSig = ParseHex("48B8000F000070080000BF5000000049898500050000");
        private static readonly byte[] CanvasSig = ParseHex("B9000F000041B870080000E8FA967106488B9D60");
        private static readonly byte[] PauseBgSig = ParseHex("41B8000F000041B9700800006A006A006A00");
        private static readonly byte[] PssrVelSig = ParseHex("48B8000F000070080000C605B52C110801488905B92C1108");
        private static readonly byte[] Disp784Sig = ParseHex("48B8000F000070080000C5F81185D0FEFFFF48898518FFFF");
        private static readonly byte[] DispFloatSig = ParseHex("000000000000000000007045000007450000000000000000");
        private static readonly byte[] TaaAllocSig = ParseHex("BB80090000B970080000488D35ED37D400488DBDC0FEFFFFC5F857C0664489A0B216050041BC5805000080B85001000000B8000F0000");
        private static readonly byte[] TaaSharpenSig = ParseHex("B9000F0000BA80090000BE70080000BF58050000");
        private static readonly byte[] TaaLowHistorySig = ParseHex("80090000800900008009000058050000FF00000000FF0000");
        private static readonly byte[] PssrResultSig = ParseHex("C78424BC030000000F0000C5FA7F8C24E800000048C78424F800000000000000C78424FC00000070080000");
        private static readonly byte[] RendTempSig = ParseHex("C7857CFDFFFF000F0000C5F8118D28FDFFFF48C78538FDFFFF00000000C7853CFDFFFF70080000");
        private static readonly byte[] RendPostSig = ParseHex("C785BCFDFFFF000F0000C5F8118DE8FAFFFF48C785F8FAFFFF00000000C785FCFAFFFF70080000");
        private static readonly byte[] FinalOutSig = ParseHex("C7855CFDFFFF000F0000C5F8118D08FDFFFF48C78518FDFFFF00000000C7851CFDFFFF70080000");
        private static readonly byte[] UiOrtho3556Sig = ParseHex("000000000000000081956340000000400000A0C100000040");
        private static readonly byte[] UiInv960Sig = ParseHex("8000005358FF7FBF8988883A000049BF00008028BD378635");
        private static readonly byte[] UiOrtho1080Sig = ParseHex("C5FA100531710A08C5F8100D35750908C5FA10153D620A08");
        private static readonly byte[] CamBcastAspectSig = ParseHex("C4E27918D0C4E279188738020000C4E269A8CBC4E2791815");
        private static readonly byte[] CamPubAspectSig = ParseHex("C5FA118060010000C5FA108338020000C5FA118064010000");

        // World map camera limits (VA 0x6fb89a0). The game keeps the visible part of the map inside a rectangle
        // authored for 16:9: viewWidth = 2 * distance * tan(fov / 2) * camera aspect ([rax+0x288]), then the
        // camera moves sideways until both edges fit. A wider view does not fit, so the camera leans on one
        // edge and jumps to the other one when the ship crosses the middle.
        //   vmulss xmm1, xmm1, [rax+0x288]  (at offset +6)
        private static readonly byte[] MapCameraLimitSig = ParseHex("C4E37921C02BC5F25988880200004584ED7427C5F81013");
        private const int MapCameraLimitInstruction = 6;
        // The 16/9 upper clamp of the 2D pointer (VA 0x8745280, at offset +12), which the selective patch keeps.
        private static readonly byte[] PointerClampSig = ParseHex("0AD7A3BC8FC2753D00000000398EE33F0000803F00000000");
        private const int PointerClampAspect = 12;

        // FontOutputSurface.cpp upper-bound validation (VA 0x12f9666 & 0x12f96b0): Astro Bot allocates
        // level-title / rescued-bot name banners up to 3456x480 (90% of the 4K UI canvas) and rejects
        // surfaces wider than displayWidth or taller than displayHeight with a solid-white 1x1 fallback.
        // Keep the 4K (3840x2160) ceiling when VideoOut is lowered to 3440x1440 (21:9) or 3840x1080 (32:9).
        private static readonly byte[] FontMaxWidthSig = ParseHex("488B054B05F30D448BB8000500004539EF7D28");
        private static readonly byte[] FontMaxWidthRep = ParseHex("488B054B05F30D41BF000F0000904539EF7D28");
        private static readonly byte[] FontMaxHeightSig = ParseHex("488B050105F30D3998040500007D34");
        private static readonly byte[] FontMaxHeightRep = ParseHex("488B050105F30D81FB700800007E34");

        // Dynamic resolution tier signatures (same 6 sites as RenderResolutionPatcher).
        private static readonly byte[] RetSwitch034Sig = ParseHex("C70780070000C70638040000C3C707000D0000C70650070000C3C707000F0000C70670080000C3");
        private static readonly byte[] JmpSwitch034Sig = ParseHex("C70780070000C70638040000EB1AC707000D0000C70650070000EB0CC707000F0000C70670080000");
        private static readonly byte[] RetSwitch12Sig = ParseHex("486304814801C8FFE0C70780090000C70658050000C3");
        private static readonly byte[] JmpSwitch12Sig = ParseHex("486304814801C8FFE0C70780090000C70658050000EB5D");
        private static readonly byte[] TierWidthTableSig = ParseHex("800700008009000080090000000D0000000F0000");
        private static readonly byte[] TierHeightTableSig = ParseHex("3804000058050000580500005007000070080000");

        /// <summary>
        /// Applies selective camera Hor+ aspect patching (with legacy fallback) and, when all native
        /// 01.019.000 sites match uniquely, upgrades VideoOut, composition canvas, render tiers, and 2D UI
        /// projection to true native ultrawide. Returns true if at least the camera aspect patch succeeded.
        /// </summary>
        internal static bool Apply(byte[] data, bool superUltrawide, Action<string>? log = null, bool patchNativeTargets = true)
        {
            log ??= _ => { };
            var profile = GetProfile(superUltrawide);
            byte[] aspectBytes = BitConverter.GetBytes(profile.AspectRatio);

            // Step 1: Selective camera aspect (preferred) or legacy all-occurrences fallback.
            bool cameraPatched = ApplySelectiveCameraAspect(data, aspectBytes, log);
            if (!cameraPatched)
            {
                cameraPatched = ReplaceAll(data, LegacyAspectBytes, aspectBytes) > 0;
                if (cameraPatched)
                    log($"ultrawide aspect ({profile.AspectCategory}:9): applied legacy all-occurrences fallback");
                else
                    return false;
            }
            else if (!TryApplyMapCameraLimits(data, profile, log))
            {
                log($"ultrawide ({profile.AspectCategory}:9): world map camera limits skipped; the map can rest off centre");
            }

            if (!patchNativeTargets)
                return true;

            // Step 2: Native VideoOut, composition targets, render tiers, and 2D UI ortho width (all-or-nothing).
            var nativeReplacements = BuildNativeReplacements(profile);
            var located = new List<(int Offset, byte[] Replacement, string Name)>();
            foreach (var site in nativeReplacements)
            {
                var matches = FindAll(data, site.Signature, site.ExpectedCount + 1);
                if (matches.Count != site.ExpectedCount)
                {
                    log($"native ultrawide targets skipped ({site.Name}: expected {site.ExpectedCount}, found {matches.Count}); keeping selective camera aspect");
                    return true;
                }
                foreach (int offset in matches)
                    located.Add((offset, site.Replacement, site.Name));
            }

            foreach (var entry in located)
                Buffer.BlockCopy(entry.Replacement, 0, data, entry.Offset, entry.Replacement.Length);

            // Step 3: Centered 16:9 HUD/menu 1920x1080 ortho (0x6a47db + 0x874b914) using rodata zero padding,
            // plus Camera::m_aspect runtime overrides (0x13de6f1 & 0x13de8e5 -> 0x8730864) so cameras whose
            // aspect is deserialized from level assets (e.g. TvHud, cutscenes) also match targetAspect.
            bool hudCentered = TryApplyCenteredHudOrtho(data, profile, log);
            bool camOverridden = TryApplyCameraAspectOverrides(data, profile, log);

            log($"native ultrawide ({profile.AspectCategory}:9): patched VideoOut/canvas/TAA/tiers/UI to {profile.OutputWidth}x{profile.OutputHeight}" +
                (hudCentered ? " (HUD 16:9 centered)" : "") +
                (camOverridden ? " (camera aspect unified)" : ""));
            return true;
        }

        // Measures the visible map width with the unpatched 16/9 constant instead of the wide camera aspect:
        // the camera then takes the same path as in 16:9 and the wider view only shows more on both sides.
        private static bool TryApplyMapCameraLimits(byte[] data, Profile profile, Action<string> log)
        {
            var limitMatches = FindAll(data, MapCameraLimitSig, 2);
            var clampMatches = FindAll(data, PointerClampSig, 2);
            if (limitMatches.Count != 1 || clampMatches.Count != 1)
                return false;

            int instruction = limitMatches[0] + MapCameraLimitInstruction;
            if (!TryMapFileOffsetToVa(data, instruction, out ulong instructionVa) ||
                !TryMapFileOffsetToVa(data, clampMatches[0] + PointerClampAspect, out ulong aspectVa))
                return false;

            long delta = (long)(aspectVa - (instructionVa + 8UL));
            if (delta < int.MinValue || delta > int.MaxValue)
                return false;

            data[instruction + 3] = 0x0D; // ModRM: [rip+disp32], xmm1
            WriteInt32(data, instruction + 4, (int)delta);
            log($"ultrawide ({profile.AspectCategory}:9): world map camera limits use the 16:9 view width (0x{aspectVa:X})");
            return true;
        }

        private static bool TryApplyCameraAspectOverrides(byte[] data, Profile profile, Action<string> log)
        {
            var bcastMatches = FindAll(data, CamBcastAspectSig, 2);
            var pubMatches = FindAll(data, CamPubAspectSig, 2);
            if (bcastMatches.Count != 1 || pubMatches.Count != 1)
                return false;

            // Locate the patched aspect float inside CamDefaultAspectSig (offset +12).
            var cam1Patched = (byte[])CamDefaultAspectSig.Clone();
            WriteSingle(cam1Patched, 12, profile.AspectRatio);
            var cam1Matches = FindAll(data, cam1Patched, 2);
            if (cam1Matches.Count != 1)
                return false;
            int aspectRawOffset = cam1Matches[0] + 12;

            if (!TryMapFileOffsetToVa(data, bcastMatches[0], out ulong bcastBaseVa) ||
                !TryMapFileOffsetToVa(data, pubMatches[0], out ulong pubBaseVa) ||
                !TryMapFileOffsetToVa(data, aspectRawOffset, out ulong aspectVa))
                return false;

            // 0x13de6f1 (bcastMatches[0] + 5, 9 bytes): vbroadcastss 0x238(%rdi), %xmm0 -> vbroadcastss disp32(%rip), %xmm0
            ulong bcastInstrNextVa = bcastBaseVa + 5UL + 9UL;
            long bcastDelta = (long)(aspectVa - bcastInstrNextVa);
            // 0x13de8e5 (pubMatches[0] + 8, 8 bytes): vmovss 0x238(%rbx), %xmm0 -> vmovss disp32(%rip), %xmm0
            ulong pubInstrNextVa = pubBaseVa + 8UL + 8UL;
            long pubDelta = (long)(aspectVa - pubInstrNextVa);
            if (bcastDelta < int.MinValue || bcastDelta > int.MaxValue ||
                pubDelta < int.MinValue || pubDelta > int.MaxValue)
                return false;

            data[bcastMatches[0] + 9] = 0x05; // ModRM: [rip+disp32], xmm0
            WriteInt32(data, bcastMatches[0] + 10, (int)bcastDelta);

            data[pubMatches[0] + 11] = 0x05; // ModRM: [rip+disp32], xmm0
            WriteInt32(data, pubMatches[0] + 12, (int)pubDelta);

            log($"native ultrawide ({profile.AspectCategory}:9): unified camera aspect readers to 0x{aspectVa:X}");
            return true;
        }

        private static bool TryMapFileOffsetToVa(byte[] data, int fileOffset, out ulong va)
        {
            va = 0;
            if (data.Length >= 0x100 && data[0] == (byte)'M' && data[1] == (byte)'Z')
            {
                int peOffset = BitConverter.ToInt32(data, 0x3C);
                if (peOffset <= 0 || peOffset + 0x108 > data.Length) return false;
                if (data[peOffset] != (byte)'P' || data[peOffset + 1] != (byte)'E' ||
                    data[peOffset + 2] != 0 || data[peOffset + 3] != 0) return false;
                int numSections = BitConverter.ToUInt16(data, peOffset + 6);
                int optHeaderSize = BitConverter.ToUInt16(data, peOffset + 20);
                if (optHeaderSize < 32 || peOffset + 24 + optHeaderSize + numSections * 40 > data.Length) return false;
                ulong imageBase = BitConverter.ToUInt64(data, peOffset + 24 + 24);
                int secTable = peOffset + 24 + optHeaderSize;
                for (int i = 0; i < numSections; i++)
                {
                    int off = secTable + i * 40;
                    uint vaddr = BitConverter.ToUInt32(data, off + 12);
                    uint rawSize = BitConverter.ToUInt32(data, off + 16);
                    uint rawPtr = BitConverter.ToUInt32(data, off + 20);
                    if (fileOffset >= rawPtr && fileOffset < rawPtr + rawSize)
                    {
                        va = imageBase + vaddr + (ulong)(fileOffset - rawPtr);
                        return true;
                    }
                }
                return false;
            }
            if (data.Length >= 64 && data[0] == 0x7F && data[1] == (byte)'E' && data[2] == (byte)'L' && data[3] == (byte)'F' && data[4] == 2)
            {
                ulong phoff = BitConverter.ToUInt64(data, 32);
                ushort phentsize = BitConverter.ToUInt16(data, 54);
                ushort phnum = BitConverter.ToUInt16(data, 56);
                if (phentsize < 56 || phoff + (ulong)phentsize * phnum > (ulong)data.Length) return false;
                for (int i = 0; i < phnum; i++)
                {
                    int off = (int)phoff + i * phentsize;
                    if (BitConverter.ToUInt32(data, off) != 1) continue;
                    ulong pOffset = BitConverter.ToUInt64(data, off + 8);
                    ulong pVaddr = BitConverter.ToUInt64(data, off + 16);
                    ulong pFilesz = BitConverter.ToUInt64(data, off + 32);
                    if ((ulong)fileOffset >= pOffset && (ulong)fileOffset < pOffset + pFilesz)
                    {
                        va = pVaddr + ((ulong)fileOffset - pOffset);
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryApplyCenteredHudOrtho(byte[] data, Profile profile, Action<string> log)
        {
            var invMatches = FindAll(data, UiInv960Sig, 2);
            var orthoMatches = FindAll(data, UiOrtho1080Sig, 2);
            if (invMatches.Count != 1 || orthoMatches.Count != 1)
                return false;

            int orthoOffset = orthoMatches[0];
            if (!TryLocateRodataSlot(data, orthoOffset, out ulong codeBaseVa, out int codeRawOffset, out ulong slotVa, out int slotRawOffset))
                return false;

            if (slotRawOffset < 0 || slotRawOffset + 16 > data.Length)
                return false;
            for (int i = 0; i < 16; i++)
            {
                if (data[slotRawOffset + i] != 0)
                    return false;
            }

            // instr_va is the vmovups [rip+disp32], xmm1 at orthoOffset + 8 (8 bytes long).
            ulong instrVa = codeBaseVa + (ulong)(orthoOffset - codeRawOffset) + 8UL;
            long delta = (long)(slotVa - (instrVa + 8UL));
            if (delta < int.MinValue || delta > int.MaxValue)
                return false;

            float s = (16.0f / 9.0f) / profile.AspectRatio;
            WriteSingle(data, invMatches[0] + 8, s / 960.0f);
            WriteSingle(data, slotRawOffset + 0, -s);
            WriteSingle(data, slotRawOffset + 4, 1.0f);
            WriteSingle(data, slotRawOffset + 8, 0.0f);
            WriteSingle(data, slotRawOffset + 12, 1.0f);
            WriteInt32(data, orthoOffset + 12, (int)delta);
            log($"native ultrawide ({profile.AspectCategory}:9): centered 2D HUD/menu ortho (scale={s:F4}, slot=0x{slotVa:X})");
            return true;
        }

        private static bool TryLocateRodataSlot(byte[] data, int codeFileOffset,
            out ulong codeBaseVa, out int codeRawOffset, out ulong slotVa, out int slotRawOffset)
        {
            codeBaseVa = 0;
            codeRawOffset = 0;
            slotVa = 0;
            slotRawOffset = 0;

            // PE64 executable (Windows AstroBot*.exe): locate .elf0 and .elf2 section headers.
            if (data.Length >= 0x100 && data[0] == (byte)'M' && data[1] == (byte)'Z')
            {
                int peOffset = BitConverter.ToInt32(data, 0x3C);
                if (peOffset <= 0 || peOffset + 0x108 > data.Length)
                    return false;
                if (data[peOffset] != (byte)'P' || data[peOffset + 1] != (byte)'E' ||
                    data[peOffset + 2] != 0 || data[peOffset + 3] != 0)
                    return false;
                int numSections = BitConverter.ToUInt16(data, peOffset + 6);
                int optHeaderSize = BitConverter.ToUInt16(data, peOffset + 20);
                if (optHeaderSize < 32 || peOffset + 24 + optHeaderSize + numSections * 40 > data.Length)
                    return false;
                ulong imageBase = BitConverter.ToUInt64(data, peOffset + 24 + 24);
                int secTable = peOffset + 24 + optHeaderSize;

                bool foundElf0 = false;
                bool foundElf2 = false;
                ulong elf2Va = 0;
                int elf2Raw = 0;
                int elf2RawSize = 0;

                for (int i = 0; i < numSections; i++)
                {
                    int off = secTable + i * 40;
                    string name = Encoding.ASCII.GetString(data, off, 8).TrimEnd('\0');
                    uint vaddr = BitConverter.ToUInt32(data, off + 12);
                    uint rawSize = BitConverter.ToUInt32(data, off + 16);
                    uint rawPtr = BitConverter.ToUInt32(data, off + 20);
                    if (name == ".elf0" && codeFileOffset >= rawPtr && codeFileOffset < rawPtr + rawSize)
                    {
                        codeBaseVa = imageBase + vaddr;
                        codeRawOffset = (int)rawPtr;
                        foundElf0 = true;
                    }
                    else if (name == ".elf2" && rawSize >= 0x100)
                    {
                        elf2Va = imageBase + vaddr;
                        elf2Raw = (int)rawPtr;
                        elf2RawSize = (int)rawSize;
                        foundElf2 = true;
                    }
                }

                if (foundElf0 && foundElf2)
                {
                    int rel = (elf2RawSize - 0x100) & ~0xF;
                    slotVa = elf2Va + (ulong)rel;
                    slotRawOffset = elf2Raw + rel;
                    return true;
                }
                return false;
            }

            // ELF64 executable (Linux AstroBot): locate PT_LOAD containing codeFileOffset and rodata target.
            if (data.Length >= 64 && data[0] == 0x7F && data[1] == (byte)'E' && data[2] == (byte)'L' && data[3] == (byte)'F' && data[4] == 2)
            {
                ulong phoff = BitConverter.ToUInt64(data, 32);
                ushort phentsize = BitConverter.ToUInt16(data, 54);
                ushort phnum = BitConverter.ToUInt16(data, 56);
                if (phentsize < 56 || phoff + (ulong)phentsize * phnum > (ulong)data.Length)
                    return false;

                bool foundCode = false;
                ulong roTargetVa = 0;
                int origDisp = BitConverter.ToInt32(data, codeFileOffset + 12);

                for (int i = 0; i < phnum; i++)
                {
                    int off = (int)phoff + i * phentsize;
                    uint pType = BitConverter.ToUInt32(data, off);
                    if (pType != 1) continue; // PT_LOAD
                    ulong pOffset = BitConverter.ToUInt64(data, off + 8);
                    ulong pVaddr = BitConverter.ToUInt64(data, off + 16);
                    ulong pFilesz = BitConverter.ToUInt64(data, off + 32);
                    if ((ulong)codeFileOffset >= pOffset && (ulong)codeFileOffset < pOffset + pFilesz)
                    {
                        codeBaseVa = pVaddr;
                        codeRawOffset = (int)pOffset;
                        ulong instrVa = pVaddr + ((ulong)codeFileOffset - pOffset) + 8UL;
                        roTargetVa = (ulong)((long)(instrVa + 8UL) + origDisp);
                        foundCode = true;
                        break;
                    }
                }

                if (!foundCode) return false;
                for (int i = 0; i < phnum; i++)
                {
                    int off = (int)phoff + i * phentsize;
                    uint pType = BitConverter.ToUInt32(data, off);
                    if (pType != 1) continue;
                    ulong pOffset = BitConverter.ToUInt64(data, off + 8);
                    ulong pVaddr = BitConverter.ToUInt64(data, off + 16);
                    ulong pFilesz = BitConverter.ToUInt64(data, off + 32);
                    if (roTargetVa >= pVaddr && roTargetVa < pVaddr + pFilesz && pFilesz >= 0x100)
                    {
                        int rel = ((int)pFilesz - 0x100) & ~0xF;
                        slotVa = pVaddr + (ulong)rel;
                        slotRawOffset = (int)pOffset + rel;
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool ApplySelectiveCameraAspect(byte[] data, byte[] aspectBytes, Action<string> log)
        {
            var m1 = FindAll(data, CamDefaultAspectSig, 2);
            var m2 = FindAll(data, CamProjectionAspectSig, 2);
            if (m1.Count != 1 || m2.Count != 1)
                return false;

            Buffer.BlockCopy(aspectBytes, 0, data, m1[0] + 12, 4);
            Buffer.BlockCopy(aspectBytes, 0, data, m2[0] + 12, 4);
            log("ultrawide camera aspect: applied selective 2-site patch (2D clamp preserved)");
            return true;
        }

        internal static (string Name, byte[] Signature, byte[] Replacement, int ExpectedCount)[] BuildTierSites(
            (int Width, int Height)[] sourceTiers, (int Width, int Height)[] targetTiers)
        {
            byte[] BuildSwitch034(byte[] template, int[] wSlots, int[] hSlots, (int Width, int Height)[] t)
            {
                var b = (byte[])template.Clone();
                WriteInt32(b, wSlots[0], t[0].Width);
                WriteInt32(b, hSlots[0], t[0].Height);
                WriteInt32(b, wSlots[1], t[3].Width);
                WriteInt32(b, hSlots[1], t[3].Height);
                WriteInt32(b, wSlots[2], t[4].Width);
                WriteInt32(b, hSlots[2], t[4].Height);
                return b;
            }

            byte[] BuildSwitch12(byte[] template, (int Width, int Height)[] t)
            {
                var b = (byte[])template.Clone();
                WriteInt32(b, 11, t[1].Width);
                WriteInt32(b, 17, t[1].Height);
                return b;
            }

            byte[] BuildTable((int Width, int Height)[] t, bool widths)
            {
                var b = new byte[20];
                for (int i = 0; i < 5; i++)
                    WriteInt32(b, i * 4, widths ? t[i].Width : t[i].Height);
                return b;
            }

            return new[]
            {
                ("return switch cases 0, 3 and 4",
                    BuildSwitch034(RetSwitch034Sig, new[] { 2, 15, 28 }, new[] { 8, 21, 34 }, sourceTiers),
                    BuildSwitch034(RetSwitch034Sig, new[] { 2, 15, 28 }, new[] { 8, 21, 34 }, targetTiers),
                    2),
                ("jump switch cases 0, 3 and 4",
                    BuildSwitch034(JmpSwitch034Sig, new[] { 2, 16, 30 }, new[] { 8, 22, 36 }, sourceTiers),
                    BuildSwitch034(JmpSwitch034Sig, new[] { 2, 16, 30 }, new[] { 8, 22, 36 }, targetTiers),
                    1),
                ("return switch cases 1 and 2",
                    BuildSwitch12(RetSwitch12Sig, sourceTiers),
                    BuildSwitch12(RetSwitch12Sig, targetTiers),
                    2),
                ("jump switch cases 1 and 2",
                    BuildSwitch12(JmpSwitch12Sig, sourceTiers),
                    BuildSwitch12(JmpSwitch12Sig, targetTiers),
                    1),
                ("tier width tables",
                    BuildTable(sourceTiers, widths: true),
                    BuildTable(targetTiers, widths: true),
                    3),
                ("tier height tables",
                    BuildTable(sourceTiers, widths: false),
                    BuildTable(targetTiers, widths: false),
                    3),
            };
        }

        // GfxSceneParameters.cpp uses this table for the normal copy sampled by wetness decals.
        internal static (string Name, byte[] Signature, byte[] Replacement, int ExpectedCount) BuildWetnessTierSite(
            (int Width, int Height)[] sourceTiers, (int Width, int Height)[] targetTiers) =>
            ("tier 16-bit size table", BuildTable16(sourceTiers), BuildTable16(targetTiers), 1);

        internal static byte[] BuildTable16((int Width, int Height)[] tiers)
        {
            var b = new byte[20];
            for (int i = 0; i < 5; i++)
            {
                WriteUInt16(b, i * 2, (ushort)tiers[i].Width);
                WriteUInt16(b, 10 + i * 2, (ushort)tiers[i].Height);
            }
            return b;
        }

        // 16x16 light-tile counts per tier (VA 0x8BEDB8C: five uint32 tile rows, then five tile columns).
        // The light-culling compute strides its per-tile light lists by the active render width, while the
        // lighting shaders read them with the column count from this table. Left at the stock 16:9 counts,
        // a narrower render leaves every tile row past the written entries without lights: the horizontal
        // cut under the Bathhouse Battle bridge, at render row ceil(W*H/3840) rounded up to a tile.
        internal static (string Name, byte[] Signature, byte[] Replacement, int ExpectedCount) BuildLightTileSite(
            (int Width, int Height)[] sourceTiers, (int Width, int Height)[] targetTiers) =>
            ("light tile count tables", BuildLightTileTables(sourceTiers), BuildLightTileTables(targetTiers), 1);

        internal static byte[] BuildLightTileTables((int Width, int Height)[] tiers)
        {
            var b = new byte[40];
            for (int i = 0; i < 5; i++)
            {
                WriteInt32(b, i * 4, (tiers[i].Height + 15) / 16);
                WriteInt32(b, 20 + i * 4, (tiers[i].Width + 15) / 16);
            }
            return b;
        }

        private static byte[] NativeVideoOutSignature(Profile profile)
        {
            var signature = (byte[])VideoOutSig.Clone();
            WriteInt32(signature, 2, profile.OutputWidth);
            WriteInt32(signature, 6, profile.OutputHeight);
            return signature;
        }

        internal static bool HasNativeVideoOut(string executable, int aspectRatio)
        {
            var profile = GetProfileForAspect(aspectRatio);
            if (profile == null)
                return false;

            // Legacy variants have the wide camera, but still present an anamorphic 16:9 VideoOut image.
            byte[] signature = NativeVideoOutSignature(profile);
            const int blockSize = 64 * 1024;
            var buffer = new byte[blockSize + signature.Length - 1];
            using var file = File.OpenRead(executable);
            int carry = 0;
            int read;
            while ((read = file.Read(buffer, carry, blockSize)) > 0)
            {
                int length = carry + read;
                if (new ReadOnlySpan<byte>(buffer, 0, length).IndexOf(signature) >= 0)
                    return true;
                carry = Math.Min(length, signature.Length - 1);
                Buffer.BlockCopy(buffer, length - carry, buffer, 0, carry);
            }
            return false;
        }

        private static (string Name, byte[] Signature, byte[] Replacement, int ExpectedCount)[] BuildNativeReplacements(Profile profile)
        {
            var list = new List<(string Name, byte[] Signature, byte[] Replacement, int ExpectedCount)>();

            list.Add(("videoout display size", VideoOutSig, NativeVideoOutSignature(profile), 1));

            var canvas = (byte[])CanvasSig.Clone();
            WriteInt32(canvas, 1, profile.OutputWidth);
            WriteInt32(canvas, 7, profile.OutputHeight);
            list.Add(("composition canvas size", CanvasSig, canvas, 1));

            var pauseBg = (byte[])PauseBgSig.Clone();
            WriteInt32(pauseBg, 2, profile.OutputWidth);
            WriteInt32(pauseBg, 8, profile.OutputHeight);
            list.Add(("pause background size", PauseBgSig, pauseBg, 1));

            var pssr = (byte[])PssrVelSig.Clone();
            WriteInt32(pssr, 2, profile.OutputWidth);
            WriteInt32(pssr, 6, profile.OutputHeight);
            list.Add(("pssr velocity size", PssrVelSig, pssr, 1));

            var disp784 = (byte[])Disp784Sig.Clone();
            WriteInt32(disp784, 2, profile.OutputWidth);
            WriteInt32(disp784, 6, profile.OutputHeight);
            list.Add(("display size 0x784de6f", Disp784Sig, disp784, 1));

            var dispFloat = (byte[])DispFloatSig.Clone();
            WriteSingle(dispFloat, 8, profile.OutputWidth);
            WriteSingle(dispFloat, 12, profile.OutputHeight);
            list.Add(("display float pair", DispFloatSig, dispFloat, 1));

            // TAA / Sharpen output targets: high = OutputWidth x OutputHeight (tier 4),
            // low = Tiers[1] (matching stock 16:9's 2432x1368 == tier 1/2 so input <= output holds
            // across all dynamic-resolution transitions and DLSS/FSR/XeSS never see a downscale).
            int lowW = profile.Tiers[1].Width;
            int lowH = profile.Tiers[1].Height;
            var taaAlloc = (byte[])TaaAllocSig.Clone();
            WriteInt32(taaAlloc, 1, lowW);
            WriteInt32(taaAlloc, 6, profile.OutputHeight);
            WriteInt32(taaAlloc, 38, lowH);
            WriteInt32(taaAlloc, 50, profile.OutputWidth);
            list.Add(("taa output alloc", TaaAllocSig, taaAlloc, 1));

            var taaSharpen = (byte[])TaaSharpenSig.Clone();
            WriteInt32(taaSharpen, 1, profile.OutputWidth);
            WriteInt32(taaSharpen, 6, lowW);
            WriteInt32(taaSharpen, 11, profile.OutputHeight);
            WriteInt32(taaSharpen, 16, lowH);
            list.Add(("taa sharpen target", TaaSharpenSig, taaSharpen, 1));

            var taaLowHistory = (byte[])TaaLowHistorySig.Clone();
            WriteInt32(taaLowHistory, 0, lowW);
            WriteInt32(taaLowHistory, 4, lowW);
            WriteInt32(taaLowHistory, 8, lowW);
            WriteInt32(taaLowHistory, 12, lowH);
            list.Add(("taa low history size", TaaLowHistorySig, taaLowHistory, 1));

            // Post-TAA / PSSR / FinalOutput 3840x2160 render targets
            var pssrResult = (byte[])PssrResultSig.Clone();
            WriteInt32(pssrResult, 7, profile.OutputWidth);
            WriteInt32(pssrResult, 39, profile.OutputHeight);
            list.Add(("pssr result target", PssrResultSig, pssrResult, 1));

            var rendTemp = (byte[])RendTempSig.Clone();
            WriteInt32(rendTemp, 6, profile.OutputWidth);
            WriteInt32(rendTemp, 35, profile.OutputHeight);
            list.Add(("renderer temp target", RendTempSig, rendTemp, 1));

            var rendPost = (byte[])RendPostSig.Clone();
            WriteInt32(rendPost, 6, profile.OutputWidth);
            WriteInt32(rendPost, 35, profile.OutputHeight);
            list.Add(("renderer post target", RendPostSig, rendPost, 1));

            var finalOut = (byte[])FinalOutSig.Clone();
            WriteInt32(finalOut, 6, profile.OutputWidth);
            WriteInt32(finalOut, 35, profile.OutputHeight);
            list.Add(("final output target", FinalOutSig, finalOut, 1));

            var ui3556 = (byte[])UiOrtho3556Sig.Clone();
            WriteSingle(ui3556, 8, 2.0f * profile.AspectRatio);
            list.Add(("2D UI ortho width", UiOrtho3556Sig, ui3556, 1));

            list.Add(("font surface max width 3840", FontMaxWidthSig, FontMaxWidthRep, 1));
            list.Add(("font surface max height 2160", FontMaxHeightSig, FontMaxHeightRep, 1));

            list.AddRange(BuildTierSites(Standard16By9Tiers, profile.Tiers));
            list.Add(BuildWetnessTierSite(Standard16By9Tiers, profile.Tiers));
            list.Add(BuildLightTileSite(Standard16By9Tiers, profile.Tiers));
            return list.ToArray();
        }

        private static void WriteUInt16(byte[] buf, int offset, ushort value) =>
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buf, offset, 2);

        private static void WriteInt32(byte[] buf, int offset, int value) =>
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buf, offset, 4);

        private static void WriteSingle(byte[] buf, int offset, float value) =>
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buf, offset, 4);

        private static List<int> FindAll(byte[] data, byte[] pattern, int maxCount)
        {
            var result = new List<int>();
            if (pattern.Length == 0 || data.Length < pattern.Length)
                return result;
            byte first = pattern[0];
            int limit = data.Length - pattern.Length;
            int i = 0;
            while (i <= limit)
            {
                int pos = Array.IndexOf(data, first, i, limit - i + 1);
                if (pos < 0)
                    break;
                bool match = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    if (data[pos + j] != pattern[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    result.Add(pos);
                    if (result.Count >= maxCount)
                        return result;
                    i = pos + pattern.Length;
                }
                else
                {
                    i = pos + 1;
                }
            }
            return result;
        }

        private static int ReplaceAll(byte[] data, byte[] pattern, byte[] replacement)
        {
            var offsets = FindAll(data, pattern, int.MaxValue);
            foreach (int pos in offsets)
                Buffer.BlockCopy(replacement, 0, data, pos, replacement.Length);
            return offsets.Count;
        }

        private static byte[] ParseHex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }
    }
}
