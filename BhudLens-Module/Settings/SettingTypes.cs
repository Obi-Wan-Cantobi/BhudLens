using System.ComponentModel;

namespace BhudLens.Settings {

    public enum WorldLayerPlacement {
        [Description("Over Game UI")]
        OverGameUi,

        [Description("Under Game Windows")]
        UnderGameWindows,

        [Description("Under Game HUD")]
        UnderGameHud
    }

}
