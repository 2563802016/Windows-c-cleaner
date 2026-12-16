using System;
using System.Windows.Media;

namespace CleanC {
public static class Icons {
    static Geometry Parse(string data) {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    // ---- Minimalist 24x24 Rounded-Stroke Line Icons (Lucide / SF Symbols style) ----
    public static readonly Geometry NavTrash = Parse(
        "M3,6 H21 M8,6 V4 A1,1 0 0 1 9,3 H15 A1,1 0 0 1 16,4 V6 M19,6 V20 A2,2 0 0 1 17,22 H7 A2,2 0 0 1 5,20 V6 M10,11 V17 M14,11 V17");

    public static readonly Geometry NavApps = Parse(
        "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z");

    public static readonly Geometry NavData = Parse(
        "M12,3 C7.6,3 4,4.6 4,6.5 C4,8.4 7.6,10 12,10 C16.4,10 20,8.4 20,6.5 C20,4.6 16.4,3 12,3 Z " +
        "M4,6.5 V17.5 C4,19.4 7.6,21 12,21 C16.4,21 20,19.4 20,17.5 V6.5 M4,12 C4,13.9 7.6,15.5 12,15.5 C16.4,15.5 20,13.9 20,12");

    public static readonly Geometry NavLarge = Parse(
        "M14,2 H6 A2,2 0 0 0 4,4 V20 A2,2 0 0 0 6,22 H18 A2,2 0 0 0 20,20 V8 Z M14,2 V8 H20 M8,13 H16 M8,17 H13");

    public static readonly Geometry NavUser = Parse(
        "M12,4 A4,4 0 1 1 8,8 A4,4 0 0 1 12,4 Z M4,20 C4,16.5 7.6,14 12,14 C16.4,14 20,16.5 20,20");

    public static readonly Geometry NavTree = Parse(
        "M4,4 H10 L12,6 H20 A2,2 0 0 1 22,8 V18 A2,2 0 0 1 20,20 H4 A2,2 0 0 1 2,18 V6 A2,2 0 0 1 4,4 Z");

    public static readonly Geometry NavMap = Parse(
        "M3,3 H13 V13 H3 Z M16,3 H21 V10 H16 Z M16,13 H21 V21 H16 Z M3,16 H13 V21 H3 Z");

    public static readonly Geometry Search = Parse(
        "M11,4 A7,7 0 1 1 4,11 A7,7 0 0 1 11,4 Z M16.2,16.2 L21,21");

    public static readonly Geometry Refresh = Parse(
        "M21,12 A9,9 0 1 1 18.4,5.6 M21,4 V9 H16");

    public static readonly Geometry Shield = Parse(
        "M12,2.5 L4.5,5.8 V11.4 C4.5,16.2 7.7,20.5 12,22 C16.3,20.5 19.5,16.2 19.5,11.4 V5.8 Z M9.2,12.2 L11.2,14.2 L15.2,10.2");

    public static readonly Geometry Lock = Parse(
        "M7,11 V7 A5,5 0 0 1 17,7 V11 M5,11 H19 A2,2 0 0 1 21,13 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 V13 A2,2 0 0 1 5,11 Z");

    public static readonly Geometry ArrowUp = Parse("M12,19 V5 M6,11 L12,5 L18,11");
    public static readonly Geometry ExportCsv = Parse("M12,3 V15 M7,10 L12,15 L17,10 M4,19 H20");
    public static readonly Geometry Sparkle = Parse("M12,3 L14,10 L21,12 L14,14 L12,21 L10,14 L3,12 L10,10 Z");
    public static readonly Geometry Feedback = Parse("M21,15 A2,2 0 0 1 19,17 H7 L3,21 V5 A2,2 0 0 1 5,3 H19 A2,2 0 0 1 21,5 Z M8,8 H16 M8,12 H13");
    public static readonly Geometry UpdateArrow = Parse("M12,3 A9,9 0 1 0 21,12 A9,9 0 0 0 12,3 Z M12,16 V8 M8.5,11.5 L12,8 L15.5,11.5");

    // ---- Row Entry Category Line Icons ----
    static readonly Geometry IconBroom  = NavTrash;
    static readonly Geometry IconWeb    = Parse("M12,2 A10,10 0 1 0 22,12 A10,10 0 0 0 12,2 Z M2,12 H22 M12,2 C14.8,5 14.8,19 12,22 C9.2,19 9.2,5 12,2");
    static readonly Geometry IconCode   = Parse("M8,8 L3,12 L8,16 M16,8 L21,12 L16,16 M13.5,5 L10.5,19");
    static readonly Geometry IconLog    = Parse("M4,6 H20 M4,12 H16 M4,18 H12");
    static readonly Geometry IconApp    = NavApps;
    static readonly Geometry IconFolder = NavTree;
    static readonly Geometry IconGpu    = Parse("M6,6 H18 V18 H6 Z M9,2 V6 M15,2 V6 M9,18 V22 M15,18 V22 M2,9 H6 M2,15 H6 M18,9 H22 M18,15 H22");
    static readonly Geometry IconDump   = Parse("M12,3 L2.5,19.5 H21.5 Z M12,10 V14 M12,17 V17.2");
    static readonly Geometry IconShield = Shield;
    static readonly Geometry IconFile   = NavLarge;

    public static Geometry GetEntryIcon(int style) {
        switch (style) {
            case 0: return IconBroom;
            case 1: return IconWeb;
            case 2: return IconCode;
            case 3: return IconLog;
            case 4: return IconApp;
            case 5: return IconFolder;
            case 6: return IconGpu;
            case 7: return IconDump;
            case 8: return IconShield;
            default: return IconFile;
        }
    }

    // Apple HIG Neutral + Crisp Emerald Icon Badge Palette
    static readonly string[] Tints = {
        "#E8F8F0", // 0 Temp: Apple Mint Tint
        "#E8F8F0", // 1 Web: Apple Mint Tint
        "#F2F2F7", // 2 Code: Apple System Gray 6
        "#F2F2F7", // 3 Logs: Apple System Gray 6
        "#F2F2F7", // 4 Apps: Apple System Gray 6
        "#F2F2F7", // 5 Folder: Apple System Gray 6
        "#F2F2F7", // 6 GPU/AppData: Apple System Gray 6
        "#FFECEB", // 7 Dumps: Apple Soft Red Tint
        "#F2F2F7", // 8 Protected: Apple System Gray 6
        "#F2F2F7"  // 9 Large File: Apple System Gray 6
    };

    static readonly string[] Inks = {
        "#059669", // 0 Temp: Emerald
        "#059669", // 1 Web: Emerald
        "#1D1D1F", // 2 Code: Apple Label
        "#6E6E73", // 3 Logs: Apple Secondary
        "#1D1D1F", // 4 Apps: Apple Label
        "#1D1D1F", // 5 Folder: Apple Label
        "#0F766E", // 6 GPU/AppData: Deep Teal
        "#D70015", // 7 Dumps: Apple System Red
        "#86868B", // 8 Protected: Apple Tertiary
        "#1D1D1F"  // 9 Large File: Apple Label
    };

    public static string GetTint(int style) {
        return (style >= 0 && style < Tints.Length) ? Tints[style] : Tints[9];
    }

    public static string GetInk(int style) {
        return (style >= 0 && style < Inks.Length) ? Inks[style] : Inks[9];
    }
}
}
