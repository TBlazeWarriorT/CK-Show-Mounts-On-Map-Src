using System;
using Unity.Collections;
using Unity.Entities;

// Wire format of a mount marker, shared by server and client. Carried in the two components a
// vanilla user marker already replicates: MapMarkerCustomDataCD (owner + magic) and NameCD (text).
internal static class MountMarkerShared
{
    // variantIndex of MapMarkerCustomDataCD identifies our markers ("MOUN").
    internal const int Magic = 0x4D4F554E;

    internal static void EncodeGuid(Hash128 guid, out long low, out long high)
    {
        var v = guid.Value;
        low = ((long)v.x << 32) | v.y;
        high = ((long)v.z << 32) | v.w;
    }

    // NameCD text: "<objectId>|<mode>|<mount name>", truncated to fit FixedString64Bytes.
    internal static FixedString64Bytes EncodeName(int objectId, int mode, string mountName)
    {
        var fs = new FixedString64Bytes();
        fs.CopyFromTruncated(objectId + "|" + mode + "|" + mountName);
        return fs;
    }

    internal static bool TryDecodeName(string text, out int objectId, out int mode, out string mountName)
    {
        objectId = 0; mode = 0; mountName = "";
        var parts = text.Split(new[] { '|' }, 3);
        if (parts.Length < 3) return false;
        if (!int.TryParse(parts[0], out objectId)) return false;
        if (!int.TryParse(parts[1], out mode)) return false;
        mountName = parts[2];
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
