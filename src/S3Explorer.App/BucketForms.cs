using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using S3Explorer.Core;

namespace S3Explorer.App;

/// <summary>
/// A form for one bucket setting. Read returns the document to save, or null when the setting should be removed.
/// Forms change the loaded document in place, so parts they do not show are kept.
/// </summary>
internal sealed record BucketForm(string Icon, string Hint, Control View, Func<XElement?> Read);

internal static class BucketForms
{
    private static readonly XNamespace Ns = "http://s3.amazonaws.com/doc/2006-03-01/";

    public static BucketForm? For(BucketConfig config, string? xml, Provider? provider = null)
    {
        XElement Root(string name)
        {
            if (xml is null) return new XElement(Ns + name);
            var root = XElement.Parse(xml);
            // Some servers leave the namespace out.
            foreach (var e in root.DescendantsAndSelf().Where(e => e.Name.Namespace == XNamespace.None)) e.Name = Ns + e.Name.LocalName;
            return root;
        }
        return config.Resource switch
        {
            "versioning" => Switch(Root("VersioningConfiguration"), "versions", "Keep old versions of files when they are replaced or deleted.", "Enable versioning for this bucket"),
            "accelerate" => Switch(Root("AccelerateConfiguration"), "speed", "Faster transfers over long distances through Amazon's edge network. Extra charges apply.", "Enable transfer acceleration"),
            "publicAccessBlock" => PublicAccess(Root("PublicAccessBlockConfiguration")),
            "ownershipControls" => Ownership(Root("OwnershipControls")),
            "encryption" => Encryption(Root("ServerSideEncryptionConfiguration")),
            "logging" => Logging(Root("BucketLoggingStatus")),
            "website" => Website(Root("WebsiteConfiguration")),
            "object-lock" => ObjectLock(Root("ObjectLockConfiguration")),
            "tagging" => Tags(Root("Tagging")),
            "cors" => Cors(Root("CORSConfiguration")),
            "lifecycle" => Lifecycle(Root("LifecycleConfiguration"), provider),
            "replication" when Root("ReplicationConfiguration") is var r && r.Elements(Ns + "Rule").Count() <= 1 => Replication(r),
            "acl" when xml is not null => Acl(Root("AccessControlPolicy")),
            _ => null, // edited as text
        };
    }

    // ---- XML helpers ----

    private static string Get(XElement? e, params string[] path)
    {
        foreach (var name in path) e = e?.Element(Ns + name);
        return e?.Value ?? "";
    }

    /// <summary>Sets or removes a child, keeping the order S3 documents.</summary>
    private static void Set(XElement parent, string name, object? value, params string[] order)
    {
        var old = parent.Element(Ns + name);
        if (value is null or "") { old?.Remove(); return; }
        if (value is not XElement && old is not null) { old.Value = value.ToString()!; return; }
        var fresh = value as XElement ?? new XElement(Ns + name, value);
        if (old is not null) { old.ReplaceWith(fresh); return; }
        var after = Array.IndexOf(order, name) is var i and >= 0 ? order[(i + 1)..] : [];
        if (parent.Elements().FirstOrDefault(e => after.Contains(e.Name.LocalName)) is { } next) next.AddBeforeSelf(fresh);
        else parent.Add(fresh);
    }

    private static XElement Child(XElement parent, string name, params string[] order)
    {
        if (parent.Element(Ns + name) is null) Set(parent, name, new XElement(Ns + name), order);
        return parent.Element(Ns + name)!;
    }

    private static string V(TextBox b) => b.Text?.Trim() ?? "";
    private static TextBox Box(string text, string hint = "") => new() { Text = text, PlaceholderText = hint };
    private static CheckBox Check(string text, bool on) => new() { Content = text, IsChecked = on };
    private static bool On(CheckBox c) => c.IsChecked == true;
    private static StackPanel Stack(params Control[] items) { var p = new StackPanel { Spacing = 10 }; p.Children.AddRange(items); return p; }
    private static Exception Bad(string text) => new InvalidOperationException(text);

    private static int? Number(TextBox box, string what)
    {
        if (V(box) == "") return null;
        return int.TryParse(V(box), out var n) && n > 0 ? n : throw Bad($"{what} must be a whole number above 0.");
    }

    private static void EnableWith(CheckBox check, Control target)
    {
        target.IsEnabled = On(check);
        check.IsCheckedChanged += (_, _) => target.IsEnabled = On(check);
    }

    // ---- Simple forms ----

    private static BucketForm Switch(XElement root, string icon, string hint, string label)
    {
        var on = Check(label, Get(root, "Status") == "Enabled");
        return new(icon, hint, on, () => { Set(root, "Status", On(on) ? "Enabled" : "Suspended"); return root; });
    }

    private static BucketForm PublicAccess(XElement root)
    {
        (string Name, string Text)[] options =
        [
            ("BlockPublicAcls", "Refuse new permissions (ACLs) that allow public access"), ("IgnorePublicAcls", "Ignore existing permissions (ACLs) that allow public access"),
            ("BlockPublicPolicy", "Refuse new bucket policies that allow public access"), ("RestrictPublicBuckets", "Limit buckets with a public policy to the owner and AWS services"),
        ];
        var boxes = options.Select(o => Check(o.Text, Get(root, o.Name) == "true")).ToArray();
        var all = Check("Block all public access", boxes.All(On));
        all.IsCheckedChanged += (_, _) => { if (all.IsKeyboardFocusWithin || all.IsPointerOver) foreach (var b in boxes) b.IsChecked = all.IsChecked; };
        foreach (var b in boxes) { b.Margin = new(24, 0, 0, 0); b.IsCheckedChanged += (_, _) => all.IsChecked = boxes.All(On); }
        return new("share", "Protects the bucket from being made public by accident.", Stack([all, .. boxes]), () =>
        {
            for (var i = 0; i < boxes.Length; i++) Set(root, options[i].Name, On(boxes[i]) ? "true" : "false");
            return root;
        });
    }

    private static BucketForm Ownership(XElement root)
    {
        (string Name, string Text)[] options =
        [
            ("BucketOwnerEnforced", "Bucket owner enforced: ACLs are off and the bucket owner owns every file (recommended)"),
            ("BucketOwnerPreferred", "Bucket owner preferred: the bucket owner owns new files uploaded with the bucket-owner-full-control ACL"),
            ("ObjectWriter", "Object writer: whoever uploads a file owns it"),
        ];
        var current = Get(root, "Rule", "ObjectOwnership");
        var radios = options.Select(o => new RadioButton { Content = new TextBlock { Text = o.Text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, IsChecked = o.Name == current, GroupName = "ownership" }).ToArray();
        return new("users", "Decides who owns files that other accounts upload.", Stack(radios), () =>
        {
            var i = Array.FindIndex(radios, r => r.IsChecked == true);
            if (i < 0) throw Bad("Choose an option.");
            Set(Child(root, "Rule"), "ObjectOwnership", options[i].Name);
            return root;
        });
    }

    private static BucketForm Encryption(XElement root)
    {
        const string none = "No default encryption setting", aes = "Amazon S3 managed keys (AES-256)", kms = "AWS KMS key";
        var defaults = root.Element(Ns + "Rule")?.Element(Ns + "ApplyServerSideEncryptionByDefault");
        var algorithm = Get(defaults, "SSEAlgorithm");
        List<string> kinds = [none, aes, kms];
        if (algorithm is not ("" or "AES256" or "aws:kms")) kinds.Add(algorithm);
        var kind = new ComboBox { ItemsSource = kinds, SelectedItem = algorithm switch { "" => none, "AES256" => aes, "aws:kms" => kms, _ => algorithm }, HorizontalAlignment = HorizontalAlignment.Stretch };
        var key = Box(Get(defaults, "KMSMasterKeyID"));
        var bucketKey = Check("Use a bucket key (fewer KMS requests)", Get(root, "Rule", "BucketKeyEnabled") == "true");
        var kmsPart = Stack(Dialogs.Field("KMS key ID:", key, "Leave empty for the default key."), bucketKey);
        void Show() => kmsPart.IsVisible = kind.SelectedItem as string is not (none or aes);
        kind.SelectionChanged += (_, _) => Show();
        Show();
        return new("lock", "Encrypts new files that are uploaded without their own encryption setting.", Stack(Dialogs.Field("Encryption:", kind, ""), kmsPart), () =>
        {
            var choice = (string)kind.SelectedItem!;
            if (choice == none) return null;
            var rule = Child(root, "Rule");
            var apply = Child(rule, "ApplyServerSideEncryptionByDefault", "ApplyServerSideEncryptionByDefault", "BucketKeyEnabled");
            Set(apply, "SSEAlgorithm", choice == aes ? "AES256" : choice == kms ? "aws:kms" : choice, "SSEAlgorithm", "KMSMasterKeyID");
            Set(apply, "KMSMasterKeyID", choice == aes ? null : V(key));
            Set(rule, "BucketKeyEnabled", choice != aes && On(bucketKey) ? "true" : null);
            return root;
        });
    }

    private static BucketForm Logging(XElement root)
    {
        var current = root.Element(Ns + "LoggingEnabled");
        var on = Check("Enable server access logging", current is not null);
        var target = Box(Get(current, "TargetBucket"));
        var prefix = Box(Get(current, "TargetPrefix"), "logs/");
        var part = Stack(Dialogs.Field("Target bucket:", target, "Must allow the log delivery service to write."), Dialogs.Field("Target prefix:", prefix, "Put at the start of each log file's name."));
        EnableWith(on, part);
        return new("script", "Records every request made to this bucket.", Stack(on, part), () =>
        {
            if (!On(on)) { current?.Remove(); return root; }
            if (V(target) == "") throw Bad("Enter the target bucket.");
            var e = Child(root, "LoggingEnabled");
            Set(e, "TargetBucket", V(target), "TargetBucket", "TargetGrants", "TargetPrefix");
            if (e.Element(Ns + "TargetPrefix") is { } p) p.Value = V(prefix); else e.Add(new XElement(Ns + "TargetPrefix", V(prefix)));
            return root;
        });
    }

    private static BucketForm Website(XElement root)
    {
        const string off = "Not a website", host = "Host a website from this bucket", redirect = "Redirect all requests to another host";
        var kind = new ComboBox
        {
            ItemsSource = new[] { off, host, redirect }, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = root.Element(Ns + "RedirectAllRequestsTo") is not null ? redirect : root.Element(Ns + "IndexDocument") is not null ? host : off,
        };
        var index = Box(Get(root, "IndexDocument", "Suffix") is { Length: > 0 } s ? s : "index.html");
        var error = Box(Get(root, "ErrorDocument", "Key"), "error.html");
        var to = Box(Get(root, "RedirectAllRequestsTo", "HostName"), "www.example.com");
        var protocol = new ComboBox { ItemsSource = new[] { "Same as the request", "https", "http" }, SelectedItem = Get(root, "RedirectAllRequestsTo", "Protocol") is { Length: > 0 } p ? p : "Same as the request" };
        var hostPart = Stack(Dialogs.Field("Index document:", index, "Shown for each folder."), Dialogs.Field("Error document:", error, "Optional."));
        var redirectPart = Stack(Dialogs.Field("Host name:", to, ""), Dialogs.Field("Protocol:", protocol, ""));
        void Show() => (hostPart.IsVisible, redirectPart.IsVisible) = (kind.SelectedItem as string == host, kind.SelectedItem as string == redirect);
        kind.SelectionChanged += (_, _) => Show();
        Show();
        return new("globe", "Serves the bucket's files as a static website. The files must also be readable by visitors.", Stack(Dialogs.Field("Website:", kind, ""), hostPart, redirectPart), () =>
        {
            switch (kind.SelectedItem as string)
            {
                case off: return null;
                case redirect:
                    if (V(to) == "") throw Bad("Enter the host name.");
                    root.RemoveNodes();
                    var r = Child(root, "RedirectAllRequestsTo");
                    Set(r, "HostName", V(to));
                    Set(r, "Protocol", protocol.SelectedIndex == 0 ? null : (string)protocol.SelectedItem!);
                    return root;
                default:
                    if (V(index) == "" || V(index).Contains('/')) throw Bad("Enter an index document without slashes.");
                    string[] order = ["IndexDocument", "ErrorDocument", "RoutingRules"];
                    Set(root, "RedirectAllRequestsTo", null);
                    Set(Child(root, "IndexDocument", order), "Suffix", V(index));
                    if (V(error) == "") Set(root, "ErrorDocument", null); else Set(Child(root, "ErrorDocument", order), "Key", V(error));
                    return root;
            }
        });
    }

    private static BucketForm ObjectLock(XElement root)
    {
        var rule = root.Element(Ns + "Rule")?.Element(Ns + "DefaultRetention");
        var on = Check("Protect new files by default", rule is not null);
        var mode = new ComboBox { ItemsSource = new[] { "GOVERNANCE", "COMPLIANCE" }, SelectedItem = Get(rule, "Mode") is { Length: > 0 } m ? m : "GOVERNANCE" };
        var years = Get(rule, "Years") != "";
        var amount = Box(years ? Get(rule, "Years") : Get(rule, "Days"));
        var unit = new ComboBox { ItemsSource = new[] { "Days", "Years" }, SelectedIndex = years ? 1 : 0 };
        var part = Stack(Dialogs.Field("Mode:", mode, "GOVERNANCE can be lifted by users with a special permission. COMPLIANCE cannot be shortened or removed by anyone, including the root user."),
            Dialogs.Field("Keep for:", amount, ""), unit);
        EnableWith(on, part);
        return new("lock", "Stops files from being deleted or replaced for a time. The bucket must have been created with Object Lock.", Stack(on, part), () =>
        {
            Set(root, "ObjectLockEnabled", "Enabled", "ObjectLockEnabled", "Rule");
            if (!On(on)) { Set(root, "Rule", null); return root; }
            var n = Number(amount, "The time") ?? throw Bad("Enter how long to keep files.");
            Set(root, "Rule", new XElement(Ns + "Rule", new XElement(Ns + "DefaultRetention", new XElement(Ns + "Mode", mode.SelectedItem), new XElement(Ns + (string)unit.SelectedItem!, n))));
            return root;
        });
    }

    private static BucketForm Replication(XElement root)
    {
        const string arn = "arn:aws:s3:::";
        var rule = root.Element(Ns + "Rule");
        var on = Check("Copy new files to another bucket", rule is not null && Get(rule, "Status") == "Enabled");
        var target = Box(Get(rule, "Destination", "Bucket") is var b && b.StartsWith(arn) ? b[arn.Length..] : b);
        var role = Box(Get(root, "Role"), "arn:aws:iam::ACCOUNT:role/NAME");
        var plain = rule?.Element(Ns + "Filter") is not { } f || f.Elements().All(e => e.Name.LocalName == "Prefix");
        var prefix = Box(Get(rule, "Filter", "Prefix") is { Length: > 0 } p ? p : Get(rule, "Prefix"));
        prefix.IsEnabled = plain;
        var part = Stack(Dialogs.Field("Destination bucket:", target, "Must already exist."), Dialogs.Field("Role (ARN):", role, "The role that S3 uses to copy the files."),
            Dialogs.Field("Only files starting with:", prefix, plain ? "Empty means the whole bucket." : "This rule has other conditions, which are kept."));
        EnableWith(on, part);
        return new("replicate", "Both buckets must have versioning enabled. Existing files are not copied.", Stack(on, part), () =>
        {
            if (!On(on))
            {
                if (rule is null) return null;
                Set(rule, "Status", "Disabled"); // switched off, not lost
                return root;
            }
            if (V(target) == "") throw Bad("Enter the destination bucket.");
            Set(root, "Role", V(role), "Role", "Rule");
            string[] order = ["ID", "Priority", "Prefix", "Filter", "Status", "SourceSelectionCriteria", "ExistingObjectReplication", "Destination", "DeleteMarkerReplication"];
            if (rule is null)
            {
                rule = new XElement(Ns + "Rule", new XElement(Ns + "ID", "rule-1"), new XElement(Ns + "Priority", 1), new XElement(Ns + "DeleteMarkerReplication", new XElement(Ns + "Status", "Disabled")));
                root.Add(rule);
            }
            Set(rule, "Status", "Enabled", order);
            if (rule.Element(Ns + "Prefix") is { } old) old.Value = V(prefix);
            else if (plain) Set(rule, "Filter", new XElement(Ns + "Filter", new XElement(Ns + "Prefix", V(prefix))), order);
            Set(Child(rule, "Destination", order), "Bucket", V(target).StartsWith("arn:") ? V(target) : arn + V(target), "Bucket", "Account", "StorageClass");
            return root;
        });
    }

    private static BucketForm Acl(XElement root)
    {
        const string groups = "http://acs.amazonaws.com/groups/global/";
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        (string Name, string Text)[] permissions = [("FULL_CONTROL", "Full control"), ("READ", "List files"), ("WRITE", "Write files"), ("READ_ACP", "Read permissions"), ("WRITE_ACP", "Write permissions")];
        var owner = Get(root, "Owner", "ID");
        static string Id(XElement? g) => new[] { Get(g, "URI"), Get(g, "ID"), Get(g, "EmailAddress") }.FirstOrDefault(x => x != "") ?? "";
        var grants = root.Descendants(Ns + "Grant").Select(g => (Grantee: g.Element(Ns + "Grantee"), Permission: Get(g, "Permission"))).ToList();
        XElement Person(string type, string child, string value) => new(Ns + "Grantee", new XAttribute(XNamespace.Xmlns + "xsi", xsi), new XAttribute(xsi + "type", type), new XElement(Ns + child, value));
        var people = new List<(string Id, string Name, XElement Grantee)> { (owner, "Owner", Person("CanonicalUser", "ID", owner)), (groups + "AuthenticatedUsers", "Any AWS Users", Person("Group", "URI", groups + "AuthenticatedUsers")), (groups + "AllUsers", "All Users", Person("Group", "URI", groups + "AllUsers")) };
        foreach (var g in grants) if (g.Grantee is not null && Id(g.Grantee) is { Length: > 0 } id && people.All(p => p.Id != id)) people.Add((id, Get(g.Grantee, "DisplayName") is { Length: > 0 } n ? n : id, new XElement(g.Grantee)));
        var grid = new Grid { ColumnDefinitions = new("2*,*,*,*,*,*") };
        void Put(Control c, int row, int column) { while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new(GridLength.Auto)); Grid.SetRow(c, row); Grid.SetColumn(c, column); grid.Children.Add(c); }
        for (var i = 0; i < permissions.Length; i++) Put(new TextBlock { Text = permissions[i].Text, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, 0, i + 1);
        var boxes = people.Select((person, r) =>
        {
            Put(new TextBlock { Text = person.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis }, r + 1, 0);
            // Some servers leave out the id when the grantee is the owner.
            return permissions.Select((p, i) => { var c = Check("", grants.Any(g => g.Permission == p.Name && (Id(g.Grantee) is { Length: > 0 } id ? id : owner) == person.Id)); Put(c, r + 1, i + 1); return c; }).ToArray();
        }).ToArray();
        return new("users", "Giving All Users access makes the bucket public.", grid, () =>
        {
            Set(root, "AccessControlList", new XElement(Ns + "AccessControlList", people.SelectMany((person, r) => permissions.Where((_, i) => On(boxes[r][i])).Select(p => new XElement(Ns + "Grant", new XElement(person.Grantee), new XElement(Ns + "Permission", p.Name))))));
            return root;
        });
    }

    // ---- Lists ----

    /// <summary>A grid with Add, Edit and Delete. The editor returns null when cancelled.</summary>
    public static Control ListEditor<T>(List<T> items, string[] columns, Func<T, string[]> show, Func<Window, T?, Task<T?>> edit) where T : class
    {
        var grid = new DataGrid { Height = 260, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, CanUserResizeColumns = true, GridLinesVisibility = DataGridGridLinesVisibility.All };
        for (var i = 0; i < columns.Length; i++) grid.Columns.Add(new DataGridTextColumn { Header = columns[i], Binding = new ReflectionBinding($"[{i}]"), CanUserSort = false, Width = columns[i] == "On" ? new DataGridLength(64) : new DataGridLength(1, DataGridLengthUnitType.Star) });
        void Refresh() => grid.ItemsSource = items.Select(show).ToList();
        var error = new TextBlock { Foreground = Avalonia.Media.Brushes.IndianRed };
        Button Make(string icon, string text, Func<Window, int, Task> action)
        {
            var b = Dialogs.Button(text, () => { }, icon: icon);
            b.Click += async (_, _) =>
            {
                error.Text = "";
                try { if (TopLevel.GetTopLevel(grid) is Window w) await action(w, grid.SelectedIndex); Refresh(); }
                catch (Exception e) { error.Text = e.Message; }
            };
            return b;
        }
        var add = Make("add", "Add", async (w, _) => { if (await edit(w, null) is { } x) items.Add(x); });
        var change = Make("pencil", "Edit", async (w, i) => { if (i >= 0 && await edit(w, items[i]) is { } x) items[i] = x; });
        var delete = Make("delete", "Delete", (_, i) => { if (i >= 0) items.RemoveAt(i); return Task.CompletedTask; });
        void Gate() => change.IsEnabled = delete.IsEnabled = grid.SelectedIndex >= 0;
        grid.SelectionChanged += (_, _) => Gate();
        Refresh();
        Gate();
        return Stack(grid, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, change, delete, error } });
    }

    /// <summary>Shows a small form. Problems are reported inside it, so nothing typed is lost.</summary>
    public static Task<T?> AskAsync<T>(Window owner, string title, Control view, Func<T> read) where T : class
    {
        var error = new TextBlock { Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        return Dialogs.ShowAsync<T?>(owner, title, Stack(view, error), w =>
        [
            Dialogs.Button("OK", () => { try { w.Close(read()); } catch (InvalidOperationException e) { error.Text = e.Message; } }, true, "check"), Dialogs.Cancel(w),
        ], view, 520);
    }

    public sealed record Pair(string Name, string Value);

    public static Control PairEditor(List<Pair> pairs, string nameLabel, Func<string, string?> check) =>
        ListEditor(pairs, [nameLabel, "Value"], p => [p.Name, p.Value], (w, old) =>
        {
            var name = Box(old?.Name ?? "");
            var value = Box(old?.Value ?? "");
            return AskAsync(w, old is null ? "Add" : "Edit", Stack(Dialogs.Field(nameLabel + ":", name, ""), Dialogs.Field("Value:", value, "")), () =>
            {
                if (V(name) == "") throw Bad($"Enter a {nameLabel.ToLowerInvariant()}.");
                if (check(V(name)) is { } problem) throw Bad(problem);
                if (pairs.Any(p => p != old && p.Name == V(name))) throw Bad($"{V(name)} is already in the list.");
                return new Pair(V(name), V(value));
            });
        });

    private static BucketForm Tags(XElement root)
    {
        var pairs = root.Descendants(Ns + "Tag").Select(t => new Pair(Get(t, "Key"), Get(t, "Value"))).ToList();
        return new("tag", "Labels for this bucket, for example to split costs.", PairEditor(pairs, "Key", _ => null), () => pairs.Count == 0 ? null
            : new XElement(Ns + "Tagging", new XElement(Ns + "TagSet", pairs.Select(p => new XElement(Ns + "Tag", new XElement(Ns + "Key", p.Name), new XElement(Ns + "Value", p.Value))))));
    }

    private static readonly string[] CorsOrder = ["ID", "AllowedHeader", "AllowedMethod", "AllowedOrigin", "ExposeHeader", "MaxAgeSeconds"];

    private static BucketForm Cors(XElement root)
    {
        var rules = root.Elements(Ns + "CORSRule").ToList();
        static string All(XElement r, string name) => string.Join(", ", r.Elements(Ns + name).Select(e => e.Value));
        return new("globe", "Lets web pages from other sites use files in this bucket.", ListEditor(rules, ["Allowed origins", "Methods", "Headers", "Max age"],
            r => [All(r, "AllowedOrigin"), All(r, "AllowedMethod"), All(r, "AllowedHeader"), Get(r, "MaxAgeSeconds")], EditCorsRule), () =>
        {
            root.Elements(Ns + "CORSRule").Remove();
            root.Add(rules);
            return rules.Count == 0 ? null : root;
        });
    }

    internal static Task<XElement?> EditCorsRule(Window w, XElement? old)
    {
        var rule = old is null ? new XElement(Ns + "CORSRule") : new XElement(old);
        TextBox Many(string name) => new() { Text = string.Join("\n", rule.Elements(Ns + name).Select(e => e.Value)), AcceptsReturn = true, Height = 60 };
        var (origins, headers, expose) = (Many("AllowedOrigin"), Many("AllowedHeader"), Many("ExposeHeader"));
        var methods = new[] { "GET", "PUT", "POST", "DELETE", "HEAD" }.Select(m => Check(m, rule.Elements(Ns + "AllowedMethod").Any(e => e.Value == m))).ToArray();
        var age = Box(Get(rule, "MaxAgeSeconds"));
        var methodRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        methodRow.Children.AddRange(methods);
        var view = Stack(Dialogs.Field("Allowed origins:", origins, "One per line, for example https://example.com. Use * for any site."), Dialogs.Field("Allowed methods:", methodRow, ""),
            Dialogs.Field("Allowed headers:", headers, "One per line. Use * for all."), Dialogs.Field("Exposed headers:", expose, "One per line. Optional."), Dialogs.Field("Max age (seconds):", age, "How long browsers may remember the answer. Optional."));
        return AskAsync(w, "CORS rule", view, () =>
        {
            static string[] Lines(TextBox b) => V(b).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var chosen = methods.Where(On).Select(m => (string)m.Content!).ToArray();
            if (Lines(origins).Length == 0) throw Bad("Enter at least one allowed origin.");
            if (chosen.Length == 0) throw Bad("Choose at least one method.");
            var seconds = Number(age, "Max age");
            var kept = rule.Elements().Where(e => !CorsOrder[1..].Contains(e.Name.LocalName)).ToList();
            IEnumerable<XElement> Make(string name, string[] values) => values.Select(v => new XElement(Ns + name, v));
            rule.ReplaceNodes(kept, Make("AllowedHeader", Lines(headers)), Make("AllowedMethod", chosen), Make("AllowedOrigin", Lines(origins)), Make("ExposeHeader", Lines(expose)),
                seconds is null ? null : new XElement(Ns + "MaxAgeSeconds", seconds));
            return rule;
        });
    }

    private static readonly string[] RuleOrder = ["Expiration", "ID", "Prefix", "Filter", "Status", "Transition", "NoncurrentVersionTransition", "NoncurrentVersionExpiration", "AbortIncompleteMultipartUpload"];

    private static BucketForm Lifecycle(XElement root, Provider? provider)
    {
        var rules = root.Elements(Ns + "Rule").ToList();
        return new("calendar", "Moves or deletes files automatically as they get older.", ListEditor(rules, ["On", "Name", "Prefix", "Actions"],
            r => [Get(r, "Status") == "Enabled" ? "✓" : "", Get(r, "ID"), Prefix(r) is { Length: > 0 } p ? p : "(whole bucket)", Actions(r)], (w, old) => EditLifecycleRule(w, old, rules.Count + 1, provider)), () =>
        {
            root.Elements(Ns + "Rule").Remove();
            root.Add(rules);
            return rules.Count == 0 ? null : root;
        });
    }

    private static string Prefix(XElement r) => new[] { Get(r, "Filter", "Prefix"), Get(r, "Filter", "And", "Prefix"), Get(r, "Prefix") }.FirstOrDefault(p => p != "") ?? "";

    private static string Actions(XElement r)
    {
        var parts = r.Elements(Ns + "Transition").Select(t => $"move to {Get(t, "StorageClass")} after {Get(t, "Days")} days").ToList();
        if (Get(r, "Expiration", "Days") is { Length: > 0 } d) parts.Add($"delete after {d} days");
        if (Get(r, "Expiration", "Date") is { Length: > 0 } date) parts.Add($"delete on {date}");
        if (Get(r, "NoncurrentVersionExpiration", "NoncurrentDays") is { Length: > 0 } n) parts.Add($"delete old versions after {n} days");
        if (Get(r, "AbortIncompleteMultipartUpload", "DaysAfterInitiation") is { Length: > 0 } a) parts.Add($"clean up uploads after {a} days");
        return string.Join(", ", parts);
    }

    internal static Task<XElement?> EditLifecycleRule(Window w, XElement? old, int number, Provider? provider = null)
    {
        var rule = old is null ? new XElement(Ns + "Rule", new XElement(Ns + "ID", $"rule-{number}"), new XElement(Ns + "Filter", new XElement(Ns + "Prefix", "")), new XElement(Ns + "Status", "Enabled")) : new XElement(old);
        // Rules with other conditions keep them; only a plain prefix can be edited here.
        var plain = rule.Element(Ns + "Filter") is not { } f || f.Elements().All(e => e.Name.LocalName == "Prefix");
        var id = Box(Get(rule, "ID"));
        var on = Check("Rule is enabled", Get(rule, "Status") == "Enabled");
        var prefix = Box(Prefix(rule));
        prefix.IsEnabled = plain;
        var transitions = rule.Elements(Ns + "Transition").ToList();
        var move = Box(Get(transitions.FirstOrDefault(), "Days"));
        var tier = Get(transitions.FirstOrDefault(), "StorageClass") is { Length: > 0 } c ? c : "STANDARD_IA";
        // MinIO tiers have names of their own.
        var target = new ComboBox { ItemsSource = MainWindow.StorageClassNames(provider).Except(["STANDARD", "REDUCED_REDUNDANCY"]).Union([tier]).ToList(), SelectedItem = tier, IsEditable = true };
        // More than one transition, or one by date, is kept as it is.
        var simpleMove = transitions.Count <= 1 && Get(transitions.FirstOrDefault(), "Date") == "";
        move.IsEnabled = target.IsEnabled = simpleMove;
        var expire = Box(Get(rule, "Expiration", "Days"));
        var simpleExpire = rule.Element(Ns + "Expiration") is not { } x || Get(x, "Days") != "";
        expire.IsEnabled = simpleExpire;
        var oldVersions = Box(Get(rule, "NoncurrentVersionExpiration", "NoncurrentDays"));
        var uploads = Box(Get(rule, "AbortIncompleteMultipartUpload", "DaysAfterInitiation"));
        var moveField = Stack(Dialogs.Field("Move to another storage class after (days):", move, simpleMove ? "" : "This rule has several moves, which are kept."), Dialogs.Field(null, target, "The storage class, or the name of a tier."));
        var oldField = Dialogs.Field("Delete old versions after (days):", oldVersions, "");
        moveField.IsVisible = provider?.Has("storageClass") != false || transitions.Count > 0;
        oldField.IsVisible = provider?.Has("versioning") != false || V(oldVersions) != "";
        var view = Stack(on, Dialogs.Field("Name:", id, ""),
            Dialogs.Field("Applies to files starting with:", prefix, plain ? "For example logs/. Empty means the WHOLE bucket." : "This rule has other conditions, which are kept."), moveField,
            Dialogs.Field("Delete files after (days):", expire, simpleExpire ? "" : "This rule deletes by date or by marker, which is kept."), oldField,
            Dialogs.Field("Clean up unfinished uploads after (days):", uploads, ""));
        return AskAsync(w, "Lifecycle rule", view, () =>
        {
            Set(rule, "ID", V(id), RuleOrder);
            Set(rule, "Status", On(on) ? "Enabled" : "Disabled", RuleOrder);
            if (plain)
            {
                rule.Element(Ns + "Prefix")?.Remove();
                Set(rule, "Filter", new XElement(Ns + "Filter", new XElement(Ns + "Prefix", V(prefix))), RuleOrder);
            }
            if (simpleMove)
                Set(rule, "Transition", Number(move, "The move time") is { } m ? new XElement(Ns + "Transition", new XElement(Ns + "Days", m), new XElement(Ns + "StorageClass", target.Text is { Length: > 0 } t ? t.Trim() : throw Bad("Enter the storage class to move files to."))) : null, RuleOrder);
            void Days(string name, string child, TextBox box, string what)
            {
                if (Number(box, what) is { } n) Set(Child(rule, name, RuleOrder), child, n);
                else Set(rule, name, null);
            }
            if (simpleExpire) Days("Expiration", "Days", expire, "The delete time");
            Days("NoncurrentVersionExpiration", "NoncurrentDays", oldVersions, "The time for old versions");
            Days("AbortIncompleteMultipartUpload", "DaysAfterInitiation", uploads, "The time for unfinished uploads");
            if (Actions(rule) == "" && !rule.Elements().Any(e => RuleOrder[5..].Contains(e.Name.LocalName) || e.Name.LocalName == "Expiration")) throw Bad("Fill in at least one action.");
            return rule;
        });
    }
}
