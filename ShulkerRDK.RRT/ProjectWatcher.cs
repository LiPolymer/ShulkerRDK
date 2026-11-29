using System.ComponentModel;
using System.Text.RegularExpressions;
using ShulkerRDK.Shared;

namespace ShulkerRDK.RRT;

public static class ProjectWatcher {
    const string LvtPath = "./shulker/tasks/hotDeploy.lvt";
    static readonly ChainedTerminal Ct = new ChainedTerminal("&9RRT").Chain("&b&oPW");
    static readonly Lock WatcherLock = new();
    static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
    static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    static readonly OrderedDictionary<string, string> PendingEvents = new(PathComparer);

    static FileSystemWatcher? _watcher;
    static Timer? _debounceTimer;
    static Regex? _eventRegex;
    static long _generation;
    static bool _isExecuting;
    static bool _timerFiredWhileExecuting;

    public static ShulkerContext? Context { private get; set; }

    [Description("文件夹监测")]
    public static void Command(string[] args, ShulkerContext sc) {
        Transition(args, sc, Ct);
    }

    public static string? Method(string[] args, LevitateExecutionContext ec) {
        ec.Logger.AddNode("&9RRT");
        ec.Logger.AddNode("&b&oPW");
        Transition(args, ec.ShulkerContext, ec.Logger);
        return null;
    }

    static void Transition(string[] args, ShulkerContext sc, IChainedLikeTerminal ct) {
        if (!Tools.TryGetSub(["start", "stop"], args, 1, ct)) return;

        if (args[1] == "stop") {
            StopWatching(ct);
            return;
        }

        string? target = Tools.CheckParamLength(args, 3) ? args[3] : sc.ProjectConfig?.RootPath;
        if (string.IsNullOrWhiteSpace(target)) {
            ct.WriteLine("&c未加载项目配置且未指定监视目录", Terminal.MessageType.Error);
            return;
        }
        Regex? filterRegex = null;
        if (Tools.CheckParamLength(args, 2)) {
            try {
                filterRegex = new Regex(args[2], RegexOptions.Compiled);
            } catch (ArgumentException ex) {
                ct.WriteLine($"&c无效的过滤正则表达式&8[&c{ex.Message}&8]", Terminal.MessageType.Error);
                return;
            }
        }

        StartWatching(target, filterRegex, ct);
    }

    static void StartWatching(string folderPath, Regex? filterRegex, IChainedLikeTerminal? ct = null) {
        StopWatching();

        if (!Directory.Exists(folderPath)) {
            ct?.WriteLine($"&c监视目录不存在&8[&7{folderPath}&8]", Terminal.MessageType.Error);
            return;
        }

        lock (WatcherLock) {
            long gen = ++_generation;
            _eventRegex = filterRegex;
            _timerFiredWhileExecuting = false;
            PendingEvents.Clear();
            _debounceTimer = new Timer(OnDebounceElapsed, gen, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher {
                Path = folderPath,
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
                Filter = "*"
            };

            _watcher.Created += OnFileChanged;
            _watcher.Changed += OnFileChanged;
            _watcher.Deleted += OnFileChanged;
            _watcher.Renamed += OnRenamed;
            _watcher.Error += OnError;

            _watcher.EnableRaisingEvents = true;
        }
        ct?.WriteLine($"&7开始监视&8[&7{folderPath}&8]");
    }

    public static void StopWatching(IChainedLikeTerminal? ct = null) {
        FileSystemWatcher? watcherToDispose;
        Timer? timerToDispose;
        lock (WatcherLock) {
            _generation++;
            watcherToDispose = _watcher;
            timerToDispose = _debounceTimer;
            _watcher = null;
            _debounceTimer = null;
            _eventRegex = null;
            _timerFiredWhileExecuting = false;
            PendingEvents.Clear();
        }
        if (watcherToDispose == null && timerToDispose == null) return;
        ct?.WriteLine("&7停止监视...");
        watcherToDispose?.Dispose();
        timerToDispose?.Dispose();
    }

    static bool IsIgnoredPath(string fullPath) {
        if (Directory.Exists(fullPath)) return true;

        string normalized = Path.GetFullPath(fullPath);
        if (IsInsideDirectory(normalized, "./shulker")) return true;

        string? outPath = Context?.ProjectConfig?.OutPath;
        if (!string.IsNullOrWhiteSpace(outPath) && IsInsideDirectory(normalized, outPath)) return true;

        return false;
    }

    static bool IsInsideDirectory(string path, string dir) {
        string fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        return path.Equals(fullDir, PathComparison)
            || path.StartsWith(fullDir + Path.DirectorySeparatorChar, PathComparison);
    }

    static void OnFileChanged(object sender, FileSystemEventArgs e) {
        if (IsIgnoredPath(e.FullPath)) return;
        Ct.WriteLine($"&8{e.ChangeType}: {e.FullPath}", Terminal.MessageType.Debug);
        string evt = e.ChangeType switch {
            WatcherChangeTypes.Changed => "changed",
            WatcherChangeTypes.Created => "created",
            WatcherChangeTypes.Deleted => "deleted",
            _ => "changed"
        } + $"|{e.FullPath}";

        Regex? regex = _eventRegex;
        if (regex != null && !regex.IsMatch(evt)) return;
        Ct.WriteLine("&7CAPTURED", Terminal.MessageType.Debug);
        ScheduleDebounce(Path.GetFullPath(e.FullPath), evt);
    }

    static void OnRenamed(object sender, RenamedEventArgs e) {
        if (IsIgnoredPath(e.FullPath)) return;
        Ct.WriteLine($"&8重命名: {e.OldFullPath} -> {e.FullPath}", Terminal.MessageType.Debug);
        string evt = $"renamed|{e.FullPath}|{e.OldFullPath}";
        Regex? regex = _eventRegex;
        if (regex != null && !regex.IsMatch($"renamed|{e.FullPath}")) return;
        Ct.WriteLine("&7CAPTURED", Terminal.MessageType.Debug);
        ScheduleDebounce(Path.GetFullPath(e.FullPath), evt, Path.GetFullPath(e.OldFullPath));
    }

    static void OnError(object sender, ErrorEventArgs e) {
        Console.WriteLine();
        Ct.WriteLine($"&c错误: {e.GetException().Message}", Terminal.MessageType.Error);
        Terminal.Write("&8[&c结束&7>&e");
    }

    static void ScheduleDebounce(string fileKey, string evt, string? removeKey = null) {
        lock (WatcherLock) {
            if (_watcher == null) return;
            if (removeKey != null) {
                if (PendingEvents.TryGetValue(removeKey, out string? prev)
                    && prev.StartsWith("renamed|", StringComparison.Ordinal)) {
                    int lastSep = prev.LastIndexOf('|');
                    int curLastSep = evt.LastIndexOf('|');
                    if (lastSep > 0 && curLastSep > 0) {
                        evt = evt[..(curLastSep + 1)] + prev[(lastSep + 1)..];
                    }
                }
                PendingEvents.Remove(removeKey);
            }

            bool preserveExistingRename = PendingEvents.TryGetValue(fileKey, out string? existing)
                && existing.StartsWith("renamed|", StringComparison.Ordinal)
                && (evt.StartsWith("changed|", StringComparison.Ordinal)
                    || evt.StartsWith("created|", StringComparison.Ordinal));
            if (!preserveExistingRename) {
                PendingEvents[fileKey] = evt;
            }
            _timerFiredWhileExecuting = false;
            _debounceTimer?.Change(800, Timeout.Infinite);
        }
    }

    static void OnDebounceElapsed(object? state) {
        long gen = state is long g ? g : -1;
        List<string> batch;
        lock (WatcherLock) {
            if (_watcher == null || gen != _generation || PendingEvents.Count == 0) return;
            if (_isExecuting) {
                _timerFiredWhileExecuting = true;
                return;
            }
            _isExecuting = true;
            _timerFiredWhileExecuting = false;
            batch = [.. PendingEvents.Values];
            PendingEvents.Clear();
        }

        while (true) {
            foreach (string evt in batch) {
                lock (WatcherLock) {
                    if (_watcher == null || gen != _generation) {
                        if (_watcher != null && _timerFiredWhileExecuting && PendingEvents.Count > 0) {
                            _timerFiredWhileExecuting = false;
                            _debounceTimer?.Change(0, Timeout.Infinite);
                        }
                        _isExecuting = false;
                        return;
                    }
                }

                try {
                    ExecuteHotDeploy(evt);
                } catch (Exception ex) {
                    Tools.DisplayException(ex, Ct, Terminal.MessageType.Error);
                }
            }

            lock (WatcherLock) {
                if (_watcher != null && gen == _generation && _timerFiredWhileExecuting && PendingEvents.Count > 0) {
                    _timerFiredWhileExecuting = false;
                    batch = [.. PendingEvents.Values];
                    PendingEvents.Clear();
                    continue;
                }
                if (_watcher != null && gen != _generation && _timerFiredWhileExecuting && PendingEvents.Count > 0) {
                    _timerFiredWhileExecuting = false;
                    _debounceTimer?.Change(0, Timeout.Infinite);
                }
                _isExecuting = false;
                break;
            }
        }
    }

    static void ExecuteHotDeploy(string evt) {
        if (Context == null) return;
        if (File.Exists(LvtPath)) {
            LevitateInterpreter li = new(Context);
            li.EnvVars["rrt.file"] = evt;
            li.RunFromFile(LvtPath);
            Terminal.Write("&8[&a执行结束&7>&e");
        } else {
            Tools.WriteAllText(LvtPath, string.Empty);
        }
    }
}
