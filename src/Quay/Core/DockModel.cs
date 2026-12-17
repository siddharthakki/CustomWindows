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

    /// <summary>What to hand the shell to get this app's icon.</summary>
    public string IconSource =>
        Pin is not null && File.Exists(Pin.Launch) ? Pin.Launch
        : DockModel.IsPackagedAppId(AppId) ? "shell:AppsFolder\\" + AppId!
        : ExePath ?? Pin?.Launch ?? "";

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
