using System.Text.Json;
using System.Text.Json.Serialization;
using LightsOut.Core;

namespace LightsOut.App;

internal sealed record SizeProfile(string Id, Preset Mode, string Name = "", double Inches = 24,
    int Width = 2560, int Height = 1440, string? Ratio = null, Alignment Alignment = Alignment.Center, bool Clip = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int IntroducedIn = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RelativePosition? Position = null)
{
    internal Preset Category => Mode == Preset.ExactFit ? Preset.Fit : Mode;

    internal string Specification => Mode switch
    {
        Preset.Diagonal => $"{Inches:G} 英寸 · {Ratio}",
        Preset.Fit => $"{Ratio} · 优先铺满",
        Preset.ExactFit => $"{Ratio} · 严格比例",
        _ => $"{Width} × {Height}"
    };

    internal string Label => string.IsNullOrWhiteSpace(Name) ? Specification : $"{Name} · {Specification}";

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Name is null || !Enum.IsDefined(Alignment) || Width <= 0 || Height <= 0 ||
            Mode is not (Preset.Diagonal or Preset.Fit or Preset.ExactFit or Preset.Custom) ||
            !double.IsFinite(Inches) || Inches <= 0 || (Ratio is null && Mode != Preset.Custom))
            throw new InvalidDataException("尺寸预设的参数无效。");
        if (Ratio != null) AspectRatio.Parse(Ratio);
        Position?.Validate();
    }

    internal LayoutRequest Layout(double panelInches) =>
        new(Mode, Alignment, Width, Height, panelInches, Inches, Ratio == null ? null : AspectRatio.Parse(Ratio), Position);
}

internal sealed record ProfileSettings(int Version, string SelectedId, List<SizeProfile> Profiles,
    string? DeviceId, Dictionary<string, double> Panels, string? GameProcess,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LaunchPath = null,
    WindowScaling Scaling = WindowScaling.ThumbnailOnly, bool PreferBorderless = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? LaunchHistory = null)
{
    internal const int CurrentVersion = 4;

    // 旧版只存了 LaunchPath。把它一起纳入历史，但文件失效时不能擅自选中另一款游戏。
    internal ProfileSettings RefreshLaunchHistory(string? selection = null)
    {
        var history = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = WindowedGame.ExistingPath(selection ?? LaunchPath);
        if (current != null && seen.Add(current)) history.Add(current);
        if (selection != null && WindowedGame.ExistingPath(LaunchPath) is { } last && seen.Add(last))
            history.Add(last);
        foreach (var entry in LaunchHistory ?? [])
            if (WindowedGame.ExistingPath(entry) is { } path && seen.Add(path)) history.Add(path);

        if (LaunchPath == current && history.SequenceEqual(LaunchHistory ?? [])) return this;
        return this with { LaunchPath = current, LaunchHistory = history };
    }

    internal static ProfileSettings Defaults()
    {
        var profiles = JsonFiles.Read<List<SizeProfile>>(Path.Combine(AppContext.BaseDirectory, "size-presets.json"));
        var settings = new ProfileSettings(CurrentVersion, profiles.First().Id, profiles, null, [], null);
        settings.Validate();
        return settings;
    }

    internal static ProfileSettings Load(string path, ProfileSettings defaults)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var version = root.GetProperty("version").GetInt32();
        if (version is >= 2 and <= CurrentVersion)
        {
            var settings = root.Deserialize<ProfileSettings>(JsonFiles.Options) ?? throw new InvalidDataException();
            if (root.TryGetProperty("launchByPreset", out var launch) && launch.ValueKind == JsonValueKind.True)
                settings = settings with { Scaling = WindowScaling.PositionOnly };
            if (settings.LaunchPath == null && root.TryGetProperty("cyberpunkPath", out var legacy) &&
                legacy.ValueKind == JsonValueKind.String && WindowedGame.ValidPath(legacy.GetString()))
                settings = settings with { LaunchPath = legacy.GetString(), Scaling = WindowScaling.PositionOnly };
            settings.Validate();
            if (version == CurrentVersion) return settings;
            settings = MigrateFactoryNames(settings);
            if (version == 3) return settings;

            // Use saved values wherever possible and only introduce factory entries added since that version.
            var saved = settings.Profiles.ToDictionary(p => p.Id);
            var profiles = new List<SizeProfile>();
            foreach (var factory in defaults.Profiles)
            {
                if (saved.Remove(factory.Id, out var existing)) profiles.Add(existing);
                else if (factory.IntroducedIn > version) profiles.Add(factory);
            }
            profiles.AddRange(settings.Profiles.Where(p => saved.ContainsKey(p.Id)));
            return settings with { Profiles = profiles };
        }
        if (version != 1) throw new InvalidDataException("未知的设置版本。");
        var old = root.Deserialize<LegacySettings>(JsonFiles.Options) ?? throw new InvalidDataException();
        string[] oldIds = ["screen-24", "max-21-9", "custom"];
        if ((uint)old.Preset >= oldIds.Length || old.Positions?.Length != oldIds.Length)
            throw new InvalidDataException("旧版预设信息不完整。");
        var migrated = defaults.Profiles.Select(profile =>
        {
            var index = Array.IndexOf(oldIds, profile.Id);
            if (index < 0) return profile;
            var updated = profile with { Alignment = old.Positions[index], Clip = old.Clip };
            return profile.Id == "custom" ? updated with { Width = old.Width, Height = old.Height } : updated;
        }).ToList();
        var result = new ProfileSettings(CurrentVersion, oldIds[(int)old.Preset], migrated, old.DeviceId, old.Panels, old.GameProcess);
        result.Validate();
        return result;
    }

    private static ProfileSettings MigrateFactoryNames(ProfileSettings settings)
    {
        var selected = settings.SelectedId;
        var profiles = new List<SizeProfile>(settings.Profiles.Count);
        foreach (var profile in settings.Profiles)
        {
            var (id, oldName) = profile.Id switch
            {
                "overwatch" => ("screen-24", "守望先锋"),
                "ff14" => ("max-21-9", "最终幻想 XIV"),
                "max-24-10" => (profile.Id, "超宽屏"),
                "custom" => (profile.Id, "自定义像素"),
                _ => (profile.Id, (string?)null)
            };
            // A hand-edited catalog can already use the new ID for a different profile.
            if (id != profile.Id && settings.Profiles.Exists(p => p.Id == id)) id = profile.Id;
            if (profile.Id == settings.SelectedId) selected = id;
            profiles.Add(profile with { Id = id, Name = profile.Name == oldName ? "" : profile.Name });
        }
        return settings with { Version = CurrentVersion, SelectedId = selected, Profiles = profiles };
    }

    private void Validate()
    {
        if (Profiles == null || !Profiles.Any(p => p?.Id == SelectedId) ||
            Profiles.Any(p => p == null) || Profiles.Select(p => p.Id).Distinct().Count() != Profiles.Count ||
            Panels == null || Panels.Values.Any(v => !double.IsFinite(v) || v <= 0))
            throw new InvalidDataException("预设列表或面板校准无效。");
        foreach (var profile in Profiles) profile.Validate();
    }

    private sealed record LegacySettings(Preset Preset, Alignment[] Positions, int Width, int Height,
        string? DeviceId, Dictionary<string, double> Panels, string? GameProcess, bool Clip);
}
