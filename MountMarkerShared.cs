using System;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

// Wire format of a mount marker: a vanilla user marker that only exists in memory, placed far outside the
// world (real position + Offset) so clients without the mod never see it. Data rides in NameCD:
// "<mount name>|<objectId>.<mode>.<owner guid>".
internal static class MountMarkerShared
{
    // variantIndex identifies our markers ("MOU2", unlike the saved dev format); the game clamps it when drawing.
    internal const int Magic = 0x4D4F5532;
    internal static readonly float3 Offset = new float3(100000f, 0f, 100000f);

    internal static float3 ToWire(float3 pos) => pos + Offset;
    // A wire position is always far out; anything else is already a world position.
    internal static float3 FromWire(float3 pos) => pos.x > Offset.x * 0.5f ? pos - Offset : pos;

    internal static void EncodeGuid(Hash128 guid, out long low, out long high)
    {
        var v = guid.Value;
        low = ((long)v.x << 32) | v.y;
        high = ((long)v.z << 32) | v.w;
    }

    // The mount name is shortened until everything fits in FixedString64Bytes.
    internal static FixedString64Bytes EncodeName(int objectId, int mode, long low, long high, string mountName)
    {
        var suffix = "|" + objectId + "." + mode + "." + low.ToString("x16") + high.ToString("x16");
        var name = mountName;
        while (true)
        {
            var fs = new FixedString64Bytes();
            fs.CopyFromTruncated(name + suffix);
            if (name.Length == 0 || fs.ToString() == name + suffix) return fs;
            name = name.Substring(0, name.Length - 1);
        }
    }

    internal static bool TryDecodeName(string text, out int objectId, out int mode, out long low, out long high, out string mountName)
    {
        objectId = 0; mode = 0; low = 0; high = 0; mountName = "";
        var bar = text.LastIndexOf('|');
        if (bar < 0) return false;
        var parts = text.Substring(bar + 1).Split('.');
        if (parts.Length != 3 || parts[2].Length != 32) return false;
        if (!int.TryParse(parts[0], out objectId) || !int.TryParse(parts[1], out mode)) return false;
        if (!TryParseHex(parts[2], 0, out low) || !TryParseHex(parts[2], 16, out high)) return false;
        mountName = text.Substring(0, bar);
        return true;
    }

    private static bool TryParseHex(string s, int start, out long value)
    {
        value = 0;
        for (int i = start; i < start + 16; i++)
        {
            int d = "0123456789abcdef".IndexOf(s[i]);
            if (d < 0) return false;
            value = (value << 4) | (uint)d;
        }
        return true;
    }
}
