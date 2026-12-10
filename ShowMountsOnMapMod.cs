using PugMod;
using UnityEngine;

// Mod entry point. The work is done by MountMarkerServerSystem (creates/updates one map marker per
// claimed mount) and MountMarkerClientSystem + MountMarkerClientPatches (draw it as a player dot).
public class ShowMountsOnMapMod : IMod
{
    internal const string Tag = "[ShowMountsOnMap] ";

    public void EarlyInit() { }
    public void Init() { Debug.Log(Tag + "loaded"); }
    public void ModObjectLoaded(UnityEngine.Object obj) { }
    public void Shutdown() { }
    public void Update() { }
}
