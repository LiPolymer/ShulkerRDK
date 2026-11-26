using System.ComponentModel;
using System.Text.RegularExpressions;
using ShulkerRDK.Shared;

namespace ShulkerRDK.RRT;

public static class ProjectWatcher {
    const string LvtPath = "./shulker/tasks/hotDeploy.lvt";
    static readonly ChainedTerminal Ct = new ChainedTerminal("&9RRT").Chain("&b&oPW");
    static readonly Lock WatcherLock = new();

    static FileSystemWatcher? _watcher;
    static Timer? _debounceTimer;
    static Regex? _eventRegex;
    static string _pendingEvent = "";
    static bool _isExecuting;
    static bool _rerunRequested;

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

        string target = sc.ProjectConfig!.RootPath;
        Regex? filterRegex = null;
        if (Tools.CheckParamLength(args, 2)) {
            try {
                filterRegex = new Regex(args[2], RegexOptions.Compiled);
            } catch (ArgumentException ex) {
                ct.WriteLine($"&c无效的过滤正则表达式&8[&c{ex.Message}&8]", Terminal.MessageType.Error);
                return;
            }
        }
        if (Tools.CheckParamLength(args, 3)) {
            target = args[3];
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
            _eventRegex = filterRegex;
            _pendingEvent = "";
            _rerunRequested = false;
            _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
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
            watcherToDispose = _watcher;
            timerToDispose = _debounceTimer;
            _watcher = null;
            _debounceTimer = null;
            _eventRegex = null;
            _rerunRequested = false;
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
        return path.Equals(fullDir, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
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
        ScheduleDebounce(evt);
    }

    static void OnRenamed(object sender, RenamedEventArgs e) {
        if (IsIgnoredPath(e.FullPath)) return;
        Ct.WriteLine($"&8重命名: {e.OldFullPath} -> {e.FullPath}", Terminal.MessageType.Debug);
        string evt = $"renamed|{e.FullPath}|{e.OldFullPath}";
        Regex? regex = _eventRegex;
        if (regex != null && !regex.IsMatch($"renamed|{e.FullPath}")) return;
        Ct.WriteLine("&7CAPTURED", Terminal.MessageType.Debug);
        ScheduleDebounce(evt);
    }

    static void OnError(object sender, ErrorEventArgs e) {
        Console.WriteLine();
        Ct.WriteLine($"&c错误: {e.GetException().Message}", Terminal.MessageType.Error);
        Terminal.Write("&8[&c结束&7>&e");
    }

    static void ScheduleDebounce(string evt) {
        lock (WatcherLock) {
            if (_watcher == null) return;
            _pendingEvent = evt;
            _debounceTimer?.Change(800, Timeout.Infinite);
        }
    }

    static void OnDebounceElapsed(object? state) {
        string evt;
        lock (WatcherLock) {
            if (_watcher == null) return;
            if (_isExecuting) {
                _rerunRequested = true;
                return;
            }
            _isExecuting = true;
            evt = _pendingEvent;
            _rerunRequested = false;
        }

        while (true) {
            try {
                ExecuteHotDeploy(evt);
            } catch (Exception ex) {
                Tools.DisplayException(ex, Ct, Terminal.MessageType.Error);
            }

            lock (WatcherLock) {
                if (_rerunRequested && _watcher != null) {
                    evt = _pendingEvent;
                    _rerunRequested = false;
                    continue;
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
