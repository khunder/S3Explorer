using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace S3Explorer.App;

/// <summary>
/// Original vector icons on a 16x16 grid. Each line is a colour and a path;
/// "colour~width" draws an outline instead of a filled shape.
/// </summary>
public static class Icons
{
    private const string Circle = "M1,8A7,7 0 1 1 15,8A7,7 0 1 1 1,8Z";
    private const string Page = "#FFFFFF M3,1H10L13,4V15H3Z|#858C96~1 M3.5,1.5H9.5L12.5,4.5V14.5H3.5Z|#858C96~1 M9.5,1.5V4.5H12.5";
    private const string Folder = "#E3A21A M1,3H6L8,5H15V14H1Z|#FFCB45 M1,6H15V14H1Z";
    private const string Bucket = "#E8833A M2,4H14L12.5,15H3.5Z|#F9C08F M2,4A6,2 0 0 1 14,4A6,2 0 0 1 2,4Z";
    private const string Down = "|#3FA535 M8,6H12V10H15L10,15.5L5,10H8Z", Up = "|#3FA535 M10,6L15,11.5H12V16H8V11.5H5Z", Right = "|#2B7CD3 M6,9H10V6L15.5,10.5L10,15V12H6Z";
    private const string Badge = "|#3FA535 M10,7H13V10H16V13H13V16H10V13H7V10H10Z";
    private const string Lock = "#E5AE12 M3,7H13V15H3Z|#8C7327~1.6 M5,7V5A3,3 0 0 1 11,5V7";
    private const string People = "#D98A3D M11,3A2.5,2.5 0 1 1 10.99,3Z M7,14C7,10 9,9 11,9C13,9 15.5,10 15.5,14Z|#3E78B5 M6,2A3,3 0 1 1 5.99,2Z M0.5,15C0.5,10 3,9 6,9C9,9 11.5,10 11.5,15Z";

    private static readonly Dictionary<string, string> Source = new()
    {
        ["add"] = "#55B43C M6,1H10V6H15V10H10V15H6V10H1V6H6Z",
        ["external"] = "#7C44C4 M6,1H10V6H15V10H10V15H6V10H1V6H6Z",
        ["delete"] = "#D8392F M3.2,1L8,5.8L12.8,1L15,3.2L10.2,8L15,12.8L12.8,15L8,10.2L3.2,15L1,12.8L5.8,8L1,3.2Z",
        ["refresh"] = "#2E9E57~2.2 M13.2,9.5A5.5,5.5 0 1 1 11.5,3.8|#2E9E57 M9.5,5.8L14.5,6.5L14,1Z",
        ["page"] = Page, ["folder"] = Folder, ["bucket"] = Bucket,
        ["download"] = Page + Down, ["upload"] = Page + Up, ["open"] = Page + Right, ["copyto"] = Page + "|#3FA535 M6,9H10V6L15.5,10.5L10,15V12H6Z",
        ["deletefile"] = Page + "|#D8392F~2.4 M7.5,8.5L14.5,15 M14.5,8.5L7.5,15", ["reload"] = Page + "|#2E9E57~1.6 M14,12A3.5,3.5 0 1 1 13,9.2|#2E9E57 M11.5,10.5L15.3,11L15,7.3Z",
        ["uploadfolder"] = Folder + Up, ["newfolder"] = Folder + Badge, ["share"] = Folder + "|#3E78B5 M11,7A2,2 0 1 1 10.99,7Z M7.5,16C7.5,12.5 9,11.6 11,11.6C13,11.6 14.5,12.5 14.5,16Z",
        ["users"] = People, ["lock"] = Lock, ["unlock"] = "#E5AE12 M3,7H13V15H3Z|#8C7327~1.6 M5,7V5A3,3 0 0 1 10.5,3.5",
        ["tag"] = "#3BA0E0 M1,1H8L15.5,8.5L8.5,15.5L1,8Z|#FFFFFF M3,4.2A1.2,1.2 0 1 1 5.4,4.2A1.2,1.2 0 1 1 3,4.2Z",
        ["ok"] = $"#3FA535 {Circle}|#FFFFFF~2 M4.5,8.2L7,10.8L11.5,5.5",
        ["check"] = "#3FA535~2.4 M2,8.5L6.2,12.7L14,3.5",
        ["clock"] = $"#FFFFFF {Circle}|#5F7A99~1.6 M1.8,8A6.2,6.2 0 1 1 14.2,8A6.2,6.2 0 1 1 1.8,8Z|#5F7A99~1.4 M8,4V8.3L10.8,10",
        ["globe"] = $"#3287CF {Circle}|#D8ECFB~1 M1.5,8H14.5 M8,1.2V14.8 M8,1.2C3.5,5 3.5,11 8,14.8 M8,1.2C12.5,5 12.5,11 8,14.8",
        ["list"] = "#5B8C7B M1,2H4V5H1Z M1,6.5H4V9.5H1Z M1,11H4V14H1Z|#9AA3AD~1.5 M6,3.5H15 M6,8H15 M6,12.5H15",
        ["storage"] = "#8593A3 M2,1.5H14V5H2Z M2,6.2H14V9.8H2Z M2,11H14V14.5H2Z|#DDE4EB M4,2.7H6V3.8H4Z M4,7.4H6V8.6H4Z M4,12.2H6V13.3H4Z",
        ["gear"] = "#6B7682~3 M4.2,8A3.8,3.8 0 1 1 11.8,8A3.8,3.8 0 1 1 4.2,8Z|#6B7682~2.2 M8,0.5V3.5 M8,12.5V15.5 M0.5,8H3.5 M12.5,8H15.5 M2.7,2.7L4.8,4.8 M11.2,11.2L13.3,13.3 M13.3,2.7L11.2,4.8 M4.8,11.2L2.7,13.3",
        ["pencil"] = "#5A636E M11,1.5L14.5,5L5.5,14L1.5,14.5L2,10.5Z|#E8C27A M2,10.5L5.5,14L1.5,14.5Z",
        ["cut"] = "#7D8791~1.5 M4,1L10,10.5 M12,1L6,10.5|#C94B40~1.6 M2.5,12.5A2,2 0 1 1 6.5,12.5A2,2 0 1 1 2.5,12.5Z M9.5,12.5A2,2 0 1 1 13.5,12.5A2,2 0 1 1 9.5,12.5Z",
        ["copy"] = "#FFFFFF M1.5,1.5H9.5V11.5H1.5Z|#6E7782~1.2 M1.5,1.5H9.5V11.5H1.5Z|#FFFFFF M5.5,4.5H14V14.5H5.5Z|#6E7782~1.2 M5.5,4.5H14V14.5H5.5Z",
        ["paste"] = "#C58B4A M2,2H14V15H2Z|#FFFFFF M4,5H12V13.5H4Z|#7B838C M5.5,0.8H10.5V3.8H5.5Z|#9AA3AD~1 M5.5,7.5H10.5 M5.5,10H10.5",
        ["info"] = $"#2F7FD0 {Circle}|#FFFFFF M7,3.5H9V5.5H7Z M7,6.8H9V12.5H7Z",
        ["help"] = $"#D9534A {Circle}|#FFFFFF M4.5,8A3.5,3.5 0 1 1 11.5,8A3.5,3.5 0 1 1 4.5,8Z",
        ["play"] = "#2F8FD0 M3,1.5L14.5,8L3,14.5Z", ["stop"] = "#2F9DB8 M2.5,2.5H13.5V13.5H2.5Z", ["failed"] = "#D8392F M3,1.5L14.5,8L3,14.5Z",
        ["cancel"] = "#D8392F~2.2 M2,8A6,6 0 1 1 14,8A6,6 0 1 1 2,8Z M3.8,3.8L12.2,12.2",
        ["queue"] = "#7D8791~1.8 M8,1V4 M8,12V15 M1,8H4 M12,8H15 M3,3L5.2,5.2 M10.8,10.8L13,13 M13,3L10.8,5.2 M5.2,10.8L3,13",
        ["sum"] = "#2F6FB8~2 M12.5,4.5V2.5H3.5L8.5,8L3.5,13.5H12.5V11.5",
        ["star"] = "#F2B01E M8,0.8L10.2,5.6L15.4,6.2L11.5,9.7L12.6,14.9L8,12.2L3.4,14.9L4.5,9.7L0.6,6.2L5.8,5.6Z",
        ["filter"] = "#2B7CD3 M1,2H15L9.8,8.5V14.5L6.2,12V8.5Z",
        ["drive"] = "#7FB6E6 M3,9A3,3 0 0 1 4,3.4A4,4 0 0 1 11.5,3A3,3 0 0 1 13,9Z|#4B5763 M1,10H15V14.5H1Z|#6FD07A M11.5,11.5H13.5V13H11.5Z",
        ["speed"] = "#DDE4EB M1,12A7,7 0 0 1 15,12Z|#5F7A99~1.5 M1.5,12A6.5,6.5 0 0 1 14.5,12Z|#D8392F~1.8 M8,11.5L11.5,6.5",
        ["sync"] = Folder + "|#2B7CD3~1.6 M7,10.5H14 M14.5,13.5H7.5|#2B7CD3 M12.5,8L15.5,10.5L12.5,12Z M9,16L6,13.5L9,12Z",
        ["replicate"] = "#2B7CD3 M1,8H7.5V14.5H1Z|#F2B01E M8.5,1H15V7.5H8.5Z|#6E7782~1.4 M4,6.5V4H6.5 M12,9.5V12H9.5",
        ["versions"] = "#1F6FB0 M1,5L8,1.5L15,5L8,8.5Z|#2F8FD0 M1,8L8,11.5L15,8V9.8L8,13.3L1,9.8Z M1,11.5L8,15L15,11.5V12.4L8,15.9L1,12.4Z",
        ["scan"] = Folder + "|#FFFFFF M7,9.5A2.8,2.8 0 1 1 12.6,9.5A2.8,2.8 0 1 1 7,9.5Z|#C0392B~1.5 M7,9.5A2.8,2.8 0 1 1 12.6,9.5A2.8,2.8 0 1 1 7,9.5Z M12,11.7L15,14.8",
        ["wrench"] = "#4F8FC7~3 M3,13L9.5,6.5|#4F8FC7 M9,1.5A4,4 0 1 0 14.8,6L12,7L9.5,4.5L10.8,1.3Z",
        ["window"] = "#FFFFFF M1,2H15V14H1Z|#4C5865 M1,2H15V5.5H1Z|#4C5865~1.2 M1.5,2.5H14.5V13.5H1.5Z|#E5AE12 M3,7.5H13V9H3Z M3,10.5H10V12H3Z",
        ["script"] = "#FFF8E3 M3,1H13V15H3Z|#7B838C~1.2 M3.5,1.5H12.5V14.5H3.5Z M5.5,5H10.5 M5.5,8H10.5 M5.5,11H9",
        ["calendar"] = "#FFFFFF M1.5,2.5H14.5V14.5H1.5Z|#D8493F M1.5,2.5H14.5V6H1.5Z|#5F7A99~1.1 M1.5,2.5H14.5V14.5H1.5Z M4.5,8.5H7 M9,8.5H11.5 M4.5,11.5H7 M9,11.5H11.5",
        ["table"] = "#1E8449 M1,1.5H15V14.5H1Z|#E9F7EF M3,4H7.3V6.5H3Z M8.7,4H13V6.5H8.7Z M3,8H7.3V10.2H3Z M8.7,8H13V10.2H8.7Z",
        ["account"] = "#F0A330 M8,1L15,4.5L8,8L1,4.5Z|#D88416 M1,4.5L8,8V15.5L1,12Z|#E8952A M15,4.5L8,8V15.5L15,12Z",
        ["exit"] = "#7B838C M2,1.5H9V14.5H2Z|#E8952A M8,6.5H11.5V4L15.5,8L11.5,12V9.5H8Z",
        ["cloud"] = "#9FB3C6 M3.5,13A3.5,3.5 0 0 1 3.5,6A4.5,4.5 0 0 1 12,5.5A3.8,3.8 0 0 1 12,13Z",
        // One icon for each kind of storage. These are drawings of our own, not the vendors' logos.
        ["p-aws"] = "#F0A330 M8,1L15,4.5L8,8L1,4.5Z|#D88416 M1,4.5L8,8V15.5L1,12Z|#E8952A M15,4.5L8,8V15.5L15,12Z",
        ["p-minio"] = "#C72C48 M0.5,3A2.5,2.5 0 0 1 3,0.5H13A2.5,2.5 0 0 1 15.5,3V13A2.5,2.5 0 0 1 13,15.5H3A2.5,2.5 0 0 1 0.5,13Z|#FFFFFF~1.8 M3.8,12V4.5L8,9L12.2,4.5V12",
        ["p-ceph"] = "#E0483E~2.2 M3.4,12.6A6.2,6.2 0 1 1 12.6,12.6|#E0483E M5.4,7.6A2.6,2.6 0 1 1 10.6,7.6A2.6,2.6 0 1 1 5.4,7.6Z|#E0483E~1.8 M6,12.8L5,15.2 M10,12.8L11,15.2",
        ["p-rustfs"] = "#B7532B~2.6 M3.8,8A4.2,4.2 0 1 1 12.2,8A4.2,4.2 0 1 1 3.8,8Z|#B7532B~2.2 M8,0.5V3 M8,13V15.5 M0.5,8H3 M13,8H15.5 M2.7,2.7L4.4,4.4 M11.6,11.6L13.3,13.3 M13.3,2.7L11.6,4.4 M4.4,11.6L2.7,13.3|#2F6FB8 M6,6H10V10H6Z",
        ["p-garage"] = "#E8952A M8,0.8L15.5,6V8H0.5V6Z|#F6C66B M2,8H14V15.2H2Z|#5A636E M4,9.5H12V15.2H4Z|#C9D1D9 M4.8,10.3H11.2V11.3H4.8Z M4.8,12.1H11.2V13.1H4.8Z M4.8,13.9H11.2V14.9H4.8Z",
        ["p-other"] = "#6E8CA8 M2,1.5H14V5H2Z M2,6.2H14V9.8H2Z M2,11H14V14.5H2Z|#DDE8F2 M4,2.7H9V3.8H4Z M4,7.4H9V8.6H4Z M4,12.2H9V13.3H4Z|#7BD88F M11.5,2.7H12.7V3.8H11.5Z M11.5,7.4H12.7V8.6H11.5Z M11.5,12.2H12.7V13.3H11.5Z",
        ["bucketfolder"] = "#E07F35 M0.5,2.5H6L7.5,4.5H15.5V14H0.5Z|#FFB273 M0.5,5.8H15.5V14H0.5Z|#E07F35 M5.5,9H10.5V10.6H5.5Z",
        ["bucketexternal"] = "#7C44C4 M0.5,2.5H6L7.5,4.5H15.5V14H0.5Z|#B48BE6 M0.5,5.8H15.5V14H0.5Z|#7C44C4 M5.5,9H10.5V10.6H5.5Z",
        ["app"] = "#1F6FB0 M0.5,3A2.5,2.5 0 0 1 3,0.5H13A2.5,2.5 0 0 1 15.5,3V13A2.5,2.5 0 0 1 13,15.5H3A2.5,2.5 0 0 1 0.5,13Z|#FFFFFF M3.5,5H12.5L11.3,13H4.7Z|#8CC4F0 M3.5,5A4.5,1.6 0 0 1 12.5,5A4.5,1.6 0 0 1 3.5,5Z",
    };

    private static readonly (string Text, string Icon)[] Commands =
    [
        ("Create New Bucket", "add"), ("Delete Bucket", "delete"), ("Refresh", "refresh"), ("Copy all", "copyto"), ("Move all", "open"), ("Download all", "download"),
        ("Edit Access Control", "users"), ("Add External", "external"), ("Mount", "drive"), ("Bucket Sharing", "share"), ("Edit Tags", "tag"), ("Edit Bucket Policy", "ok"),
        ("Edit Logging", "script"), ("Edit Website", "globe"), ("Edit Versioning", "versions"), ("Default Encryption", "lock"), ("Public Access", "share"), ("Object Ownership", "users"),
        ("Object Lock", "lock"), ("Default retention", "lock"), ("Update retention", "clock"), ("Update legal", "ok"), ("Transfer Acc", "speed"), ("Cross-Region", "replicate"),
        ("Lifecycle", "calendar"), ("CORS", "globe"), ("Intelligent Tiering Conf", "storage"), ("Generate Web", "clock"), ("Change Storage", "storage"), ("Server", "lock"), ("CloudFront", "cloud"),
        ("Properties", "info"), ("Open", "open"), ("Download", "download"), ("Upload file", "upload"), ("Upload folder", "uploadfolder"), ("Uploading", "filter"), ("Cut", "cut"), ("Copy to", "copyto"), ("Copy", "copy"),
        ("Paste", "paste"), ("Move to", "open"), ("Rename", "pencil"), ("Delete", "delete"), ("Create New Folder", "newfolder"), ("Restore", "uploadfolder"), ("Edit Permissions", "users"),
        ("Edit HTTP", "window"), ("Edit Object Tags", "tag"), ("Select", "list"), ("Invert", "list"), ("Advanced", "gear"), ("Export", "table"), ("Encrypt", "lock"), ("Decrypt", "unlock"),
        ("Retention", "clock"), ("Legal", "ok"), ("Add current", "add"), ("Default HTTP", "window"), ("Default Object", "tag"), ("Default Storage", "storage"), ("Compression", "page"),
        ("Access Manager", "users"), ("Folder Sync", "sync"), ("Uncompleted", "upload"), ("Security", "scan"), ("Diagnostics", "wrench"), ("Options", "gear"), ("About", "info"),
        ("Add new account", "add"), ("Manage accounts", "account"), ("Exit", "exit"), ("New window", "window"), ("Start", "play"), ("Stop", "stop"), ("Cancel", "cancel"),
    ];

    private static readonly Dictionary<string, IImage> Cache = [];
    public static IEnumerable<string> Names => Source.Keys;

    public static IImage Get(string name)
    {
        if (Cache.TryGetValue(name, out var image)) return image;
        var group = new DrawingGroup();
        // Keeps every icon on the full grid, whatever its shapes cover.
        group.Children.Add(new GeometryDrawing { Brush = Brushes.Transparent, Geometry = Geometry.Parse("M0,0H16V16H0Z") });
        foreach (var layer in Source[name].Split('|'))
        {
            var space = layer.IndexOf(' ');
            var style = layer[..space].Split('~');
            var brush = new SolidColorBrush(Color.Parse(style[0]));
            group.Children.Add(style.Length == 1
                ? new GeometryDrawing { Brush = brush, Geometry = Geometry.Parse(layer[(space + 1)..]) }
                : new GeometryDrawing { Pen = new Pen(brush, double.Parse(style[1], System.Globalization.CultureInfo.InvariantCulture)), Geometry = Geometry.Parse(layer[(space + 1)..]) });
        }
        return Cache[name] = new DrawingImage(group);
    }

    public static string? ForCommand(string text) =>
        text.Length > 3 && text.All(c => char.IsUpper(c) || c == '_') ? "storage"
        : Commands.FirstOrDefault(c => text.StartsWith(c.Text, StringComparison.Ordinal)).Icon;

    public static Image Image(string name, double size = 16) => new() { Source = Get(name), Width = size, Height = size };

    /// <summary>Icon followed by text, for buttons and headers.</summary>
    public static Control Label(string icon, string text, double size = 16) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 5,
        Children = { Image(icon, size), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
    };
}
