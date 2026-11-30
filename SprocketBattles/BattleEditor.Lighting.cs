namespace SprocketBattles;

public sealed partial class BattleEditor
{
    void TickBattleLighting()
    {
        var mode = Battle.Mode;
        var lighting = Battle.Playing;
        if (editing || mode != null && suspendedEditor.Matches(mode.GetInstanceID(), mode.gameObject.scene.handle))
            lighting = file;
        BattleLighting.Update(mode, lighting, view != null && view.enabled ? view : UnityEngine.Camera.main);
        BattleLighting.Fog(mode, lighting, editing && !previewing);
    }

    public void OnDestroy() => BattleLighting.Restore();
}
