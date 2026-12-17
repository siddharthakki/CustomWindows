namespace Quay.Core;

/// <summary>A top-level application window, as the dock sees it.</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, string? ExePath, string? AppId, bool IsMinimized);

/// <summary>One icon on the dock: a pinned app, a running app, or both.</summary>
public sealed class DockItem
{
    public required string Key { get; init; }
    public required string Name { get; set; }
    public PinnedApp? Pin { get; init; }
    public string? ExePath { get; init; }
    public string? AppId { get; init; }
    /// <summary>Windows in z-order, topmost first.</summary>
    public List<WindowInfo> Windows { get; } = new();

    public bool IsPinned => Pin is not null;
    public bool IsRunning => Windows.Count > 0;

    /// <summary>What to hand the shell to get this app's icon, best first: the pin's shortcut, the app's Start entry, its exe.</summary>
    public IEnumerable<string> IconSources()
    {
        if (Pin is not null && (File.Exists(Pin.Launch) || Pin.Launch.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)))
            yield return Pin.Launch;
        // Start's entry for the app: the real logo for Store apps and web apps (a Gmail window is chrome.exe).
        if (!string.IsNullOrEmpty(AppId)) yield return "shell:AppsFolder\\" + AppId;
        if (!string.IsNullOrEmpty(ExePath)) yield return ExePath;
    }

    /// <summary>What to start when the app is not running.</summary>
    public string? LaunchTarget =>
        Pin is not null && (File.Exists(Pin.Launch) || Pin.Launch.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) ? Pin.Launch
        : DockModel.IsPackagedAppId(AppId) ? "shell:AppsFolder\\" + AppId!
        : ExePath ?? Pin?.ExePath;
}

/// <summary>Merges pinned apps and live windows into the ordered list of dock items.</summary>
public static class DockModel
{
    /// <summary>Packaged (Store/MSIX) AppUserModelIDs look like PackageFamilyName!AppId.</summary>
    public static bool IsPackagedAppId(string? appId) => !string.IsNullOrEmpty(appId) && appId.Contains('!');

    public static string KeyFor(string? appId, string? exePath) =>
        !string.IsNullOrEmpty(appId) ? "id:" + appId.ToLowerInvariant() : "exe:" + Normalize(exePath);

    public static string Normalize(string? path) => (path ?? "").Trim().ToLowerInvariant();

    /// <summary>
    /// The package family of an exe inside a Store app's install folder:
    /// ...\WindowsApps\5319275A.WhatsAppDesktop_2.2647.101.0_x64__cv1g1gvanyjgm\WhatsApp.Root.exe → "5319275A.WhatsAppDesktop_cv1g1gvanyjgm".
    /// </summary>
    public static string? PackageFamilyFromPath(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        var parts = exePath.Split('\\', '/');
        int i = Array.FindIndex(parts, p => p.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= parts.Length) return null;
        // Name_Version_Architecture_ResourceId_PublisherId; the family is Name_PublisherId.
        var f = parts[i + 1].Split('_');
        return f.Length == 5 && f[0].Length > 0 && f[4].Length > 0 ? $"{f[0]}_{f[4]}" : null;
    }

    /// <summary>
    /// Pins of Store apps saved as their exe (Windows won't start those directly, and their icon is a generic one) are
    /// turned into Start entries. appsFolder lists Start's entries as (name, AppUserModelID). True when a pin changed.
    /// </summary>
    public static bool RepairStorePins(List<PinnedApp> pins, IReadOnlyList<(string Name, string ParsingName)> appsFolder)
    {
        bool changed = false;
        foreach (var pin in pins)
        {
            if (!string.IsNullOrEmpty(pin.AppId) || PackageFamilyFromPath(pin.ExePath ?? pin.Launch) is not { } family) continue;
            var matches = appsFolder.Where(a => a.ParsingName.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0) continue;
            string exeName = Path.GetFileNameWithoutExtension(pin.ExePath ?? pin.Launch);
            // A package can hold several apps: prefer the one named like the exe, else its first.
            var app = matches.Where(a => a.ParsingName.EndsWith("!" + exeName, StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(matches[0]).First();
            pin.AppId = app.ParsingName;
            pin.Launch = "shell:AppsFolder\\" + app.ParsingName;
            if (!string.IsNullOrWhiteSpace(app.Name)) pin.Name = app.Name;
            changed = true;
        }
        return changed;
    }

    public static bool Matches(PinnedApp pin, WindowInfo w)
    {
        if (!string.IsNullOrEmpty(pin.AppId) && !string.IsNullOrEmpty(w.AppId))
            return string.Equals(pin.AppId, w.AppId, StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrEmpty(pin.ExePath) && !string.IsNullOrEmpty(w.ExePath)
               && Normalize(pin.ExePath) == Normalize(w.ExePath);
    }

    /// <param name="runningOrder">Keys of unpinned running apps in first-seen order. Updated in place so icons don't reshuffle.</param>
    /// <param name="nameFor">Display name for an unpinned running app.</param>
    public static List<DockItem> Build(IReadOnlyList<PinnedApp> pins, IReadOnlyList<WindowInfo> windows,
        List<string> runningOrder, Func<WindowInfo, string> nameFor)
    {
        var items = pins.Select(p => new DockItem
        {
            Key = "pin:" + (string.IsNullOrEmpty(p.AppId) ? Normalize(p.ExePath ?? p.Launch) : p.AppId.ToLowerInvariant()),
            Name = p.Name, Pin = p, ExePath = p.ExePath, AppId = p.AppId,
        }).ToList();

        var unpinned = new Dictionary<string, DockItem>();
        foreach (var w in windows)
        {
            // Prefer an AppId match over an exe match (e.g. two PWAs share msedge.exe but have different AppIds).
            var owner = items.FirstOrDefault(i => !string.IsNullOrEmpty(i.Pin!.AppId) && !string.IsNullOrEmpty(w.AppId)
                                                  && string.Equals(i.Pin.AppId, w.AppId, StringComparison.OrdinalIgnoreCase))
                        ?? items.FirstOrDefault(i => Matches(i.Pin!, w));
            if (owner is not null) { owner.Windows.Add(w); continue; }

            string key = KeyFor(w.AppId, w.ExePath);
            if (!unpinned.TryGetValue(key, out var item))
            {
                item = new DockItem { Key = key, Name = nameFor(w), ExePath = w.ExePath, AppId = w.AppId };
                unpinned[key] = item;
            }
            item.Windows.Add(w);
        }

        runningOrder.RemoveAll(k => !unpinned.ContainsKey(k));
        foreach (var k in unpinned.Keys) if (!runningOrder.Contains(k)) runningOrder.Add(k);
        items.AddRange(runningOrder.Select(k => unpinned[k]));
        return items;
    }

    /// <summary>Builds the pin that "Keep in Dock" stores for a running app.</summary>
    public static PinnedApp PinFor(DockItem item) => new()
    {
        Name = item.Name,
        Launch = IsPackagedAppId(item.AppId) ? "shell:AppsFolder\\" + item.AppId : item.ExePath ?? "",
        ExePath = item.ExePath,
        AppId = item.AppId,
    };
}
