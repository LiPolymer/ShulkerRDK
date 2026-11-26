using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using ShulkerRDK.Prismarine.Shared;
using ShulkerRDK.Shared;
using TridentCore.Abstractions;
using TridentCore.Abstractions.Accounts;
using TridentCore.Abstractions.Extensions;
using TridentCore.Abstractions.FileModels;
using TridentCore.Abstractions.Tasks;
using TridentCore.Core.Engines.Deploying;
using TridentCore.Core.Engines.Launching;
using TridentCore.Core.Exceptions;
using TridentCore.Core.Igniters;
using TridentCore.Core.Services.Instances;

namespace ShulkerRDK.Prismarine.Services;

public static class InstanceLaunchService {
    static readonly Lock LogLock = new();

    public static bool Deploy(string? key, bool fullCheck, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!InstanceService.Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (InstanceService.IsRunning(key)) {
            ct.WriteLine($"&c实例正在运行或部署中&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        ct.WriteLine($"&7开始部署实例 &8[&b{key}&8]" + (fullCheck ? " &8(&e全量校验&8)" : ""));

        IObservable<InstanceActivity> activities;
        try {
            activities = TridentServices.InstanceManager.Deploy(key, new DeployOptions(fullCheck));
        } catch (Exception ex) {
            ct.WriteLine($"&c无法启动部署&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        }

        DeployStage? lastStage = null;
        int lastBucket = -1;
        DateTime lastReportAt = DateTime.MinValue;

        IDisposable sub = activities.Subscribe(activity => {
            if (activity is not InstanceActivity.Deploying dep) return;

            if (dep.CurrentStage != lastStage) {
                lastStage = dep.CurrentStage;
                lastBucket = -1;
                lastReportAt = DateTime.UtcNow;
                ct.WriteLine($"  &7阶段 &8[&b{FormatDeployStage(dep.CurrentStage)}&8]");
            }

            if (dep.Progress is ActivityProgress.Determinate det && det.Total > 0) {
                int percent = (int)Math.Clamp(Math.Round(det.Current / det.Total * 100.0), 0, 100);
                int bucket = percent / 20;
                DateTime now = DateTime.UtcNow;
                if (percent > 0 && (bucket > lastBucket || (now - lastReportAt).TotalSeconds >= 1.5)) {
                    lastBucket = bucket;
                    lastReportAt = now;
                    string detail = string.IsNullOrWhiteSpace(det.Stage) ? "" : $" &8({InstanceService.SanitizeForTerminal(det.Stage)})";
                    ct.WriteLine($"    &8[&b{percent,3}%&8] &7{(long)det.Current}/{(long)det.Total}{detail}");
                }
            }
        });

        bool cancelRequested = false;
        ConsoleCancelEventHandler cancelHandler = (_, e) => {
            e.Cancel = true;
            if (!cancelRequested) {
                cancelRequested = true;
                ct.WriteLine($"&e正在取消部署 &8[&7{key}&8]...", Terminal.MessageType.Warn);
                TridentServices.InstanceManager.Abort(key);
            }
        };

        Console.CancelKeyPress += cancelHandler;
        try {
            TridentServices.WaitForActivityAsync(activities).GetAwaiter().GetResult();
            ct.WriteLine($"&a部署完成 &8[&b{key}&8]");
            return true;
        } catch (OperationCanceledException) {
            ct.WriteLine($"&e部署已取消 &8[&7{key}&8]", Terminal.MessageType.Warn);
            return false;
        } catch (Exception ex) {
            ct.WriteLine($"&c部署失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        } finally {
            Console.CancelKeyPress -= cancelHandler;
            sub.Dispose();
        }
    }

    public static bool Launch(
        string? key,
        LaunchMode mode,
        string? serverOverride,
        string? javaHomeOverride,
        uint? memoryOverride,
        string? usernameOverride,
        IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!InstanceService.Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (InstanceService.IsRunning(key)) {
            ct.WriteLine($"&c实例正在运行或部署中&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        Profile profile = TridentServices.ProfileManager.GetImmutable(key);
        LaunchSettings cfg = PrismarineConfig.Instance.Launch;

        uint width = profile.GetOverride(Profile.OVERRIDE_WINDOW_WIDTH, cfg.WindowWidth);
        uint height = profile.GetOverride(Profile.OVERRIDE_WINDOW_HEIGHT, cfg.WindowHeight);
        uint maxMemory = memoryOverride ?? profile.GetOverride(Profile.OVERRIDE_JAVA_MAX_MEMORY, cfg.MaxMemory);
        string? server = serverOverride
                         ?? profile.GetOverride(Profile.OVERRIDE_BEHAVIOR_CONNECT_SERVER, cfg.QuickConnectAddress);
        string? additionalArgs = profile.GetOverride(Profile.OVERRIDE_JAVA_ADDITIONAL_ARGUMENTS, cfg.AdditionalArguments);
        string? commandWrapper = profile.GetOverride(Profile.OVERRIDE_BEHAVIOR_COMMAND_WRAPPER, cfg.CommandWrapperTemplate);

        string? effectiveJava = javaHomeOverride ?? profile.GetOverride<string>(Profile.OVERRIDE_JAVA_HOME);
        IReadOnlyList<(uint? Major, string Home)> javaVault = PrismarineConfig.Instance.BuildJavaVault(effectiveJava);
        IAccount account = AccountResolver.ResolveOffline(usernameOverride);

        bool backgroundManaged = mode == LaunchMode.FireAndForget;
        LaunchMode effectiveMode = backgroundManaged ? LaunchMode.Managed : mode;

        LaunchOptions launchOptions = new(
            brand: "ShulkerRDK.Prismarine",
            launchMode: effectiveMode,
            account: account,
            windowSize: (width, height),
            quickConnectAddress: string.IsNullOrWhiteSpace(server) ? null : server,
            maxMemory: maxMemory,
            additionalArguments: additionalArgs,
            commandWrapperTemplate: commandWrapper);

        string modeLabel = backgroundManaged ? "Background (Managed)" : mode.ToString();
        ct.WriteLine(
            $"&7启动实例 &8[&b{key}&8] &7模式:&b{modeLabel} &7玩家:&b{account.Username} &7内存:&b{maxMemory}MB" +
            (!string.IsNullOrWhiteSpace(server) ? $" &7服务器:&b{server}" : ""));

        IObservable<InstanceActivity> activities;
        try {
            activities = TridentServices.InstanceManager.Launch(key, launchOptions, javaVault);
        } catch (Exception ex) {
            ct.WriteLine($"&c无法启动实例&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        }

        IDisposable? scrapSub = null;
        IDisposable? stateSub = null;
        bool processAnnounced = false;

        if (mode == LaunchMode.Managed) {
            scrapSub = TridentServices.InstanceManager.Scraps
                .Where(x => x.Key == key)
                .Subscribe(static x => WriteGameScrap(x.Scrap));

            stateSub = activities.Subscribe(activity => {
                if (!processAnnounced && activity is InstanceActivity.Running { ProcessId: { } pid }) {
                    processAnnounced = true;
                    ct.WriteLine($"&a游戏进程已启动 &8[&7PID &b{pid}&8] &7(按 Ctrl+C 停止游戏)");
                }
            });
        }

        bool cancelRequested = false;
        ConsoleCancelEventHandler cancelHandler = (_, e) => {
            e.Cancel = true;
            if (!cancelRequested) {
                cancelRequested = true;
                ct.WriteLine($"&e正在停止实例 &8[&7{key}&8]...", Terminal.MessageType.Warn);
                TridentServices.InstanceManager.Abort(key);
            }
        };

        Console.CancelKeyPress += cancelHandler;
        try {
            if (backgroundManaged) {
                InstanceActivity started = activities
                    .FirstAsync(static x => x.IsCompleted || x is InstanceActivity.Running { ProcessId: not null })
                    .ToTask()
                    .GetAwaiter()
                    .GetResult();

                if (started.State == ActivityState.Faulted) {
                    throw started.FailureReason ?? new InvalidOperationException("Launch failed");
                }

                if (started.State == ActivityState.Cancelled) {
                    ct.WriteLine($"&e启动已取消 &8[&7{key}&8]", Terminal.MessageType.Warn);
                    return false;
                }

                int? pid = (started as InstanceActivity.Running)?.ProcessId;
                string pidText = pid.HasValue ? $"PID &b{pid.Value}&7, " : "";
                ct.WriteLine($"&a实例已在后台启动 &8[&b{key}&8] &8(&7{pidText}可用 &binst stop {key} &7/ &binst detach {key}&8)");
                return true;
            }

            InstanceActivity final = TridentServices.WaitForActivityAsync(activities).GetAwaiter().GetResult();

            if (mode == LaunchMode.Debug) {
                string dumpPath = Path.GetFullPath(Path.Combine(PathDef.Default.DirectoryOfBuild(key), "trident.launch.dump.txt"));
                ct.WriteLine($"&a已生成调试启动转储 &8[&b{dumpPath}&8]");
                return true;
            }

            if (final is InstanceActivity.Running running) {
                switch (running.Outcome) {
                    case LaunchOutcome.Detached:
                        ct.WriteLine($"&e实例已分离至后台 &8[&7{key}&8]", Terminal.MessageType.Warn);
                        break;
                    case LaunchOutcome.Aborted:
                        ct.WriteLine($"&e游戏已停止 &8[&7{key}&8]", Terminal.MessageType.Warn);
                        break;
                    default:
                        ct.WriteLine($"&a游戏已退出 &8[&b{key}&8]");
                        break;
                }
            } else {
                ct.WriteLine($"&a游戏已退出 &8[&b{key}&8]");
            }

            return true;
        } catch (OperationCanceledException) {
            ct.WriteLine($"&e游戏已停止 &8[&7{key}&8]", Terminal.MessageType.Warn);
            return false;
        } catch (ProcessFaultedException pfe) {
            ct.WriteLine($"&c游戏异常退出 &8[&c退出码 {pfe.ExitCode}&8]", Terminal.MessageType.Error);
            return false;
        } catch (LockUnavailableException) {
            ct.WriteLine($"&c实例尚未部署&8[&7{key}&8]&c, 请先运行 &binst deploy {key} &c或 &binst run {key}", Terminal.MessageType.Error);
            return false;
        } catch (Exception ex) {
            ct.WriteLine($"&c启动失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        } finally {
            Console.CancelKeyPress -= cancelHandler;
            stateSub?.Dispose();
            scrapSub?.Dispose();
        }
    }

    public static bool Run(
        string? key,
        LaunchMode mode,
        bool fullCheck,
        string? serverOverride,
        string? javaHomeOverride,
        uint? memoryOverride,
        string? usernameOverride,
        IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        if (!Deploy(canonicalKey, fullCheck, ct)) return false;
        return Launch(canonicalKey, mode, serverOverride, javaHomeOverride, memoryOverride, usernameOverride, ct);
    }

    public static bool Stop(string? key, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!InstanceService.IsRunning(key)) {
            ct.WriteLine($"&e实例未在运行&8[&7{key}&8]", Terminal.MessageType.Warn);
            return false;
        }

        TridentServices.InstanceManager.Abort(key);
        ct.WriteLine($"&a已发送停止信号 &8[&b{key}&8]");
        return true;
    }

    public static bool Detach(string? key, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!InstanceService.IsRunning(key)) {
            ct.WriteLine($"&e实例未在运行&8[&7{key}&8]", Terminal.MessageType.Warn);
            return false;
        }

        TridentServices.InstanceManager.Detach(key);
        ct.WriteLine($"&a已分离实例 &8[&b{key}&8]");
        return true;
    }

    static void WriteGameScrap(Scrap scrap) {
        (string levelLabel, string color) = scrap.Level switch {
            ScrapLevel.Error => ("ERR", "&c"),
            ScrapLevel.Warning => ("WRN", "&e"),
            ScrapLevel.Information => ("INF", "&a"),
            _ => ("MC ", "&b")
        };

        string time = string.IsNullOrWhiteSpace(scrap.Time) ? "--:--:--" : InstanceService.SanitizeForTerminal(scrap.Time);
        string thread = string.IsNullOrWhiteSpace(scrap.Thread) ? "" : $"/{InstanceService.SanitizeForTerminal(scrap.Thread)}";
        string sender = string.IsNullOrWhiteSpace(scrap.Sender) ? "" : $" &8[{InstanceService.SanitizeForTerminal(scrap.Sender)}]";
        string prefix = $"&8[&7{time} {color}{levelLabel}&8{thread}]{sender}&r ";

        lock (LogLock) {
            Terminal.GetCurrentProvider().Write(prefix);
            Console.WriteLine(scrap.Message);
        }
    }

    static string FormatDeployStage(DeployStage stage) => stage switch {
        DeployStage.LoadLock => "读取锁定 (LoadLock)",
        DeployStage.InstallVanilla => "安装原版 (InstallVanilla)",
        DeployStage.ProcessLoader => "处理加载器 (ProcessLoader)",
        DeployStage.ApplyLaunchPatch => "应用补丁 (ApplyLaunchPatch)",
        DeployStage.SyncPackages => "同步依赖包 (SyncPackages)",
        DeployStage.SelectRuntime => "选择 Java 运行时 (SelectRuntime)",
        DeployStage.PersistLock => "写入锁定 (PersistLock)",
        DeployStage.PlanDeployment => "规划部署 (PlanDeployment)",
        DeployStage.ExecuteDeployment => "执行部署 (ExecuteDeployment)",
        _ => stage.ToString()
    };
}
