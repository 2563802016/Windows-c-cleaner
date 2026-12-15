using System;
using System.Windows.Media;

namespace CleanC {
public static class Icons {
    static Geometry Parse(string data) {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    // ---- Navigation & UI Chrome Vector Icons (24x24 coordinate space) ----
    public static readonly Geometry BrandBroom = Parse(
        "M15.2,2.4 C15.7,1.9 16.5,1.9 17.0,2.4 L18.6,4.0 C19.1,4.5 19.1,5.3 18.6,5.8 L13.4,11.0 L10.0,7.6 Z " +
        "M8.4,8.6 L12.4,12.6 L11.0,14.0 L7.0,10.0 Z " +
        "M5.8,10.8 L10.2,15.2 L5.2,20.8 L2.6,18.2 L4.0,15.5 L2.2,14.8 Z " +
        "M18.5,2.5 L19.2,4.3 L21.0,5.0 L19.2,5.7 L18.5,7.5 L17.8,5.7 L16.0,5.0 L17.8,4.3 Z");

    public static readonly Geometry NavTrash = Parse(
        "M9,3 V4 H4 V6 H5 V19 A2,2 0 0 0 7,21 H17 A2,2 0 0 0 19,19 V6 H20 V4 H15 V3 H9 Z " +
        "M7,6 H17 V19 H7 V6 Z M9,8 V17 H11 V8 H9 Z M13,8 V17 H15 V8 H13 Z");

    public static readonly Geometry NavApps = Parse(
        "M4,4 H10 V10 H4 V4 Z M14,4 H20 V10 H14 V4 Z M4,14 H10 V20 H4 V14 Z " +
        "M14,14 H20 V20 H14 V14 Z M6,6 V8 H8 V6 H6 Z M16,6 V8 H18 V6 H16 Z M6,16 V18 H8 V16 H6 Z");

    public static readonly Geometry NavData = Parse(
        "M12,3 C7.6,3 4,4.8 4,7 V17 C4,19.2 7.6,21 12,21 C16.4,21 20,19.2 20,17 V7 C20,4.8 16.4,3 12,3 Z " +
        "M12,5 C15.3,5 18,6.1 18,7 C18,7.9 15.3,9 12,9 C8.7,9 6,7.9 6,7 C6,6.1 8.7,5 12,5 Z " +
        "M6,10.2 C7.6,11.1 9.7,11.5 12,11.5 C14.3,11.5 16.4,11.1 18,10.2 V12.5 C18,13.4 15.3,14.5 12,14.5 C8.7,14.5 6,13.4 6,12.5 V10.2 Z " +
        "M6,15.2 C7.6,16.1 9.7,16.5 12,16.5 C14.3,16.5 16.4,16.1 18,15.2 V17 C18,17.9 15.3,19 12,19 C8.7,19 6,17.9 6,17 V15.2 Z");

    public static readonly Geometry NavLarge = Parse(
        "M6,2 H14 L20,8 V20 A2,2 0 0 1 18,22 H6 A2,2 0 0 1 4,20 V4 A2,2 0 0 1 6,2 Z " +
        "M13,3.5 V9 H18.5 L13,3.5 Z M7,12 H17 V14 H7 V12 Z M7,16 H14 V18 H7 V16 Z");

    public static readonly Geometry NavUser = Parse(
        "M12,4 A4,4 0 1 1 8,8 A4,4 0 0 1 12,4 Z " +
        "M12,14 C16.4,14 20,15.8 20,18 V20 H4 V18 C4,15.8 7.6,14 12,14 Z");

    public static readonly Geometry NavTree = Parse(
        "M10,4 L12,6 H20 A2,2 0 0 1 22,8 V18 A2,2 0 0 1 20,20 H4 A2,2 0 0 1 2,18 V6 A2,2 0 0 1 4,4 H10 Z " +
        "M4,8 V18 H20 V8 H4 Z");

    public static readonly Geometry NavMap = Parse(
        "M3,3 H13 V13 H3 V3 Z M15,3 H21 V9 H15 V3 Z M15,11 H21 V21 H15 V11 Z M3,15 H13 V21 H3 V15 Z");

    public static readonly Geometry Search = Parse(
        "M10.5,3 A7.5,7.5 0 1 1 3,10.5 A7.5,7.5 0 0 1 10.5,3 Z M10.5,5 A5.5,5.5 0 1 0 16,10.5 A5.5,5.5 0 0 0 10.5,5 Z " +
        "M16.2,14.8 L21,19.6 L19.6,21 L14.8,16.2 Z");

    public static readonly Geometry Refresh = Parse(
        "M17.6,6.4 A8,8 0 1 0 19.7,14 H17.6 A6,6 0 1 1 16.2,7.8 L13.5,10.5 H20.5 V3.5 L17.6,6.4 Z");

    public static readonly Geometry Shield = Parse(
        "M12,2 L4,5.5 V11.2 C4,16.4 7.4,21.1 12,22.5 C16.6,21.1 20,16.4 20,11.2 V5.5 L12,2 Z " +
        "M10.6,15.6 L7.2,12.2 L8.6,10.8 L10.6,12.8 L15.4,8.0 L16.8,9.4 L10.6,15.6 Z");

    public static readonly Geometry Lock = Parse(
        "M12,2 A4,4 0 0 1 16,6 V9 H18 A2,2 0 0 1 20,11 V19 A2,2 0 0 1 18,21 H6 A2,2 0 0 1 4,19 V11 A2,2 0 0 1 6,9 H8 V6 A4,4 0 0 1 12,2 Z " +
        "M12,4 A2,2 0 0 0 10,6 V9 H14 V6 A2,2 0 0 0 12,4 Z M12,13 A1.6,1.6 0 1 0 13.6,14.6 A1.6,1.6 0 0 0 12,13 Z");

    public static readonly Geometry ChevronRight = Parse("M9,6 L15,12 L9,18 L7.6,16.6 L12.2,12 L7.6,7.4 Z");
    public static readonly Geometry ChevronDown  = Parse("M6,9 L12,15 L18,9 L16.6,7.6 L12,12.2 L7.4,7.6 Z");
    public static readonly Geometry ArrowUp      = Parse("M12,4 L5,11 L6.4,12.4 L11,7.8 V20 H13 V7.8 L17.6,12.4 L19,11 Z");
    public static readonly Geometry ExportCsv    = Parse("M12,3 V13.2 L15.6,9.6 L17,11 L11,17 L5,11 L6.4,9.6 L10,13.2 V3 H12 Z M4,19 H18 V21 H4 V19 Z");
    public static readonly Geometry Sparkle      = Parse("M12,2 L14.2,9.8 L22,12 L14.2,14.2 L12,22 L9.8,14.2 L2,12 L9.8,9.8 Z");

    // ---- Row Entry Category Icons ----
    static readonly Geometry IconBroom   = NavTrash;
    static readonly Geometry IconWeb = Parse(
        "M12,2 A10,10 0 1 0 22,12 A10,10 0 0 0 12,2 Z " +
        "M16.9,8 H14.5 C14.2,6.7 13.7,5.5 13,4.5 C14.8,5.1 16.2,6.4 16.9,8 Z " +
        "M12,4.1 C12.8,5.3 13.4,6.6 13.7,8 H10.3 C10.6,6.6 11.2,5.3 12,4.1 Z " +
        "M4.3,14 C4.1,13.4 4,12.7 4,12 C4,11.3 4.1,10.6 4.3,10 H7.7 C7.6,10.7 7.5,11.3 7.5,12 C7.5,12.7 7.6,13.3 7.7,14 H4.3 Z " +
        "M5.1,16 H7.5 C7.8,17.3 8.3,18.5 9,19.5 C7.2,18.9 5.8,17.6 5.1,16 Z " +
        "M7.5,8 H5.1 C5.8,6.4 7.2,5.1 9,4.5 C8.3,5.5 7.8,6.7 7.5,8 Z " +
        "M12,19.9 C11.2,18.7 10.6,17.4 10.3,16 H13.7 C13.4,17.4 12.8,18.7 12,19.9 Z " +
        "M14.3,14 H9.7 C9.6,13.3 9.5,12.7 9.5,12 C9.5,11.3 9.6,10.7 9.7,10 H14.3 C14.4,10.7 14.5,11.3 14.5,12 C14.5,12.7 14.4,13.3 14.3,14 Z " +
        "M15,19.5 C15.7,18.5 16.2,17.3 16.5,16 H18.9 C18.2,17.6 16.8,18.9 15,19.5 Z " +
        "M16.3,14 C16.4,13.3 16.5,12.7 16.5,12 C16.5,11.3 16.4,10.7 16.3,10 H19.7 C19.9,10.6 20,11.3 20,12 C20,12.7 19.9,13.4 19.7,14 H16.3 Z");
    static readonly Geometry IconCode    = Parse("M8.6,16.6 L4,12 L8.6,7.4 L7.2,6 L1.2,12 L7.2,18 Z M15.4,16.6 L20,12 L15.4,7.4 L16.8,6 L22.8,12 L16.8,18 Z M13.8,5 L10.2,19 L8.4,18.5 L12,4.5 Z");
    static readonly Geometry IconLog     = Parse("M4,5 H20 V7 H4 V5 Z M4,10 H16 V12 H4 V10 Z M4,15 H20 V17 H4 V15 Z M4,19 H12 V21 H4 V19 Z");
    static readonly Geometry IconApp     = NavApps;
    static readonly Geometry IconFolder  = NavTree;
    static readonly Geometry IconGpu     = Parse("M6,6 H18 V18 H6 V6 Z M8,8 V16 H16 V8 H8 Z M9,2 H11 V5 H9 V2 Z M13,2 H15 V5 H13 V2 Z M9,19 H11 V22 H9 V19 Z M13,19 H15 V22 H13 V19 Z M2,9 H5 V11 H2 V9 Z M2,13 H5 V15 H2 V13 Z M19,9 H22 V11 H19 V9 Z M19,13 H22 V15 H19 V13 Z");
    static readonly Geometry IconDump    = Parse("M12,2 L2,20 H22 L12,2 Z M11,9 H13 V14 H11 V9 Z M11,16 H13 V18 H11 V16 Z");
    static readonly Geometry IconShield  = Shield;
    static readonly Geometry IconFile    = NavLarge;

    public static Geometry GetEntryIcon(int style) {
        switch (style) {
            case 0: return IconBroom;   // Temp files
            case 1: return IconWeb;     // Web cache
            case 2: return IconCode;    // Code / package cache
            case 3: return IconLog;     // Diagnostic logs
            case 4: return IconApp;     // Installed apps
            case 5: return IconFolder;  // User folders / directories
            case 6: return IconGpu;     // GPU / shader / app data
            case 7: return IconDump;    // Crash dumps
            case 8: return IconShield;  // Protected / keep
            default: return IconFile;   // Large files / generic files
        }
    }

    // Harmonized Stylish Emerald / Mint / Botanical Accent Colors
    static readonly string[] Tints = {
        "#DCFCE7", // 0 Temp: Mint Ice
        "#CCFBF1", // 1 Web: Seafoam Teal
        "#ECFCCB", // 2 Code: Sage Lime
        "#FEF3C7", // 3 Logs: Warm Champagne
        "#D1FAE5", // 4 Apps: Jade Mist
        "#E6F4EA", // 5 Folder: Soft Forest
        "#E0F2FE", // 6 GPU/AppData: Glacial Mint
        "#FFE4E6", // 7 Dumps: Soft Rose
        "#E9EFEA", // 8 Protected: Mineral Sage
        "#FEF9C3"  // 9 Large File: Pale Sun
    };

    static readonly string[] Inks = {
        "#059669", // 0 Temp: Emerald
        "#0F766E", // 1 Web: Deep Teal
        "#4D7C0F", // 2 Code: Olive Moss
        "#B45309", // 3 Logs: Warm Ochre
        "#047857", // 4 Apps: Deep Emerald
        "#15803D", // 5 Folder: Pine Green
        "#0369A1", // 6 GPU/AppData: Cool Slate Blue
        "#BE123C", // 7 Dumps: Crimson
        "#475E52", // 8 Protected: Slate Pine
        "#A16207"  // 9 Large File: Bronze
    };

    public static string GetTint(int style) {
        return (style >= 0 && style < Tints.Length) ? Tints[style] : Tints[9];
    }

    public static string GetInk(int style) {
        return (style >= 0 && style < Inks.Length) ? Inks[style] : Inks[9];
    }
}
}
