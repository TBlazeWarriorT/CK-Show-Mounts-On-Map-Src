using PugMod;
using UnityEngine;

// Mod entry point. The work is done by MountMarkerServerSystem (one in-memory map marker per claimed mount)
// and MountMarkerClientSystem + the Harmony patches in MountMarkerClient.cs (draw it as a player dot).
public class ShowMountsOnMapMod : IMod
{
    internal const string Tag = "[ShowMountsOnMap] ";

    public void EarlyInit() { }
    public void Init() { Debug.Log(Tag + "loaded"); }
    public void ModObjectLoaded(UnityEngine.Object obj) { }
    public void Shutdown() { }
    public void Update() { }
}
