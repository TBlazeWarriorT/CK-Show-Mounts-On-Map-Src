using System;
using Unity.Collections;
using Unity.Entities;

// Wire format of a mount marker. It is a valid vanilla user marker (real icon), so a save stays
// healthy without the mod; our data rides in NameCD: "<mount name>|<objectId>.<mode>.<owner guid>".
internal static class MountMarkerShared
{
    // variantIndex identifies our markers ("MOUO"); the game clamps it when drawing.
    internal const int Magic = 0x4D4F554F;
    // Markers of the first dev format had an invalid icon: the server deletes them.
    internal const int LegacyMagic = 0x4D4F554E;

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

    // "RolyPolyMount" -> "Roly Poly".
    internal static string DisplayType(int objectId)
    {
        var s = ((ObjectID)objectId).ToString();
        if (s.EndsWith("Mount", StringComparison.Ordinal) && s.Length > 5) s = s.Substring(0, s.Length - 5);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    internal static string DisplayMode(int mode)
    {
        switch ((CommandedMountState)mode)
        {
            case CommandedMountState.Stay: return "Stay";
            case CommandedMountState.Follow: return "Follow";
            default: return "None";
        }
    }
}
