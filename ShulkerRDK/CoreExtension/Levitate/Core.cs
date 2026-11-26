using System.Diagnostics;
using System.Text.RegularExpressions;
using ShulkerRDK.CoreExtension.Shared;
using ShulkerRDK.Shared;

namespace ShulkerRDK.CoreExtension.Levitate;

public static class Core {
    static void AddAttribute(LevitateExecutionContext ec) {
        ec.Logger.AddNode("&9&oLevitate");
    }

    public static string? Run(string[] args,LevitateExecutionContext ec) {
        AddAttribute(ec);
        if (args.Length > 1) {
            string path = Path.Combine(ec.WorkingDir,args[1]);
            switch (args.Length) {
                case 3 when args[2] == "new":
                    new LevitateInterpreter(ec.ShulkerContext).RunFromFile(path);
                    break;
                case 3:
                    ec.Logger.WriteLine($"&8[&e{ec.CurrentLine}&8]&7未知的参数&8[&7{args[0]} &7{args[1]} &c{args[2]}&8]",Terminal.MessageType.Error);
                    break;
                case 2:
                    ec.Interpreter.RunFromFile(path);
                    break;
                default:
                    ec.Logger.WriteLine($"&8[&e{ec.CurrentLine}&8]&7参数错误[{args}]",Terminal.MessageType.Error);
                    break;
            }
        } else {
            ec.Logger.WriteLine($"&8[&e{ec.CurrentLine}&8]&7参数不全&8[&7{args[0]} &c__&8]",Terminal.MessageType.Error);
        }
        return null;
    }

    public static string? Import(string[] args,LevitateExecutionContext ec) {
        AddAttribute(ec);
        ec.Logger.AddNode("&7import");
        if (args.Length > 1) {
            string key = args[1];
            if (ec.ShulkerContext.Extensions.TryGetValue(key,out IShulkerExtension? ext)) {
                Tools.MergeDict(ec.Interpreter.Methods,ext.LevitateMethods);
                Tools.MergeDict(ec.Interpreter.Aliases,ext.LevitateAliases);
            } else {
                ec.Logger.WriteLine($"&c未能找到已注册的扩展&8[&c{args[1]}&8],请检查是否正确安装",Terminal.MessageType.Error);
            }
        } else {
            ec.Logger.WriteLine("&7未提供扩展ID",Terminal.MessageType.Error);
        }
        return null;
    }

    public static string? Echo(string[] args,LevitateExecutionContext ec) {
        string content = string.Empty;
        if (args.Length > 1) {
            content = args[1];
        }
        ec.Logger.WriteLine(content);
        return null;
    }

    public static string? Input(string[] args,LevitateExecutionContext ec) {
        string content = string.Empty;
        if (args.Length > 1) {
            content = args[1];
        }
        ConsoleColor color = Console.ForegroundColor;
        Terminal.Write(content);
        string? input = Console.ReadLine();
        Terminal.Write("&r");
        Console.ForegroundColor = color;
        return input;
    }

    public static string? Var(string[] args,LevitateExecutionContext ec) {
        if (!Tools.CheckParamLength(args,1,ec)) return null;
        if (!Tools.CheckParamLength(args,2,ec)) return null;
        if (ec.Vars.TryGetValue(args[1],out string? _)) {
            ec.Vars[args[1]] = args[2];
        } else {
            ec.Vars.Add(args[1],args[2]);
        }
        return null;
    }

    public static string? EnvVars(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&9Env");
        if (!Tools.TryGetSub(["get","set"],args,1,ec)) return null;
        if (!Tools.CheckParamLength(args,2,ec)) return null;
        switch (args[1]) {
            case "get":
                if (ec.EnvVars.TryGetValue(args[2],out string? envVar)) {
                    return envVar;
                }
                ec.Logger.WriteLine($"未定义的环境变量&8[&c{args[2]}&8]",Terminal.MessageType.Warn);
                break;
            case "set":
                if (!Tools.CheckParamLength(args,3,ec)) return null;
                if (ec.EnvVars.TryGetValue(args[2],out string? _)) {
                    ec.Logger.WriteLine($"已将环境变量&8[&7{args[2]}&8]修改为&8[&7{args[3]}&8]");
                    ec.EnvVars[args[2]] = args[3];
                } else {
                    ec.Logger.WriteLine($"已将环境变量&8[&7{args[2]}&8]定义为&8[&7{args[3]}&8]");
                    ec.EnvVars.Add(args[2],args[3]);
                }
                break;
        }
        return null;
    }

    public static string? Copy(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&9Copy");
        if (!Tools.CheckParamLength(args,1,ec)) return null;
        string src = args[1];
        bool isOverwrite = true;
        string? ignoreRegex = null;
        if (args.Length > 3) {
            if (!Tools.TryGetSub(["true","false"],args,3,ec)) return null;
            isOverwrite = args[3] switch {
                "true" => true,
                "false" => false,
                _ => isOverwrite
            };
            if (args.Length > 4) {
                ignoreRegex = args[4];
            }
        }
        Regex? filter = null;
        if (ignoreRegex != null) {
            try {
                filter = new Regex(ignoreRegex);
            } catch (Exception e) {
                ec.Logger.WriteLine($"&c解析表达式时遇到问题&8[&7{e.Message}&8]", Terminal.MessageType.Error);
                return null;
            }
        }
        string dest;
        if (Directory.Exists(src)) {
            if (args.Length > 2) {
                dest = args[2];
            } else {
                string? parentDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(src)));
                if (string.IsNullOrEmpty(parentDir)) {
                    ec.Logger.WriteLine($"&c无法推导目标目录&8[&7{src}&8]",Terminal.MessageType.Error);
                    return null;
                }
                dest = parentDir;
            }
            ec.Logger.WriteLine($"&7正在复制&8[&7{src}&8]>[&7{dest}&8]");
            string[] files = Directory.GetFiles(src,"*",SearchOption.AllDirectories);
            foreach (string file in files) {
                if (filter != null && filter.IsMatch(file)) {
                    ec.Logger.WriteLine($"&7忽略&8[&7{file}&8]",Terminal.MessageType.Debug);
                    continue;
                }
                ec.Logger.WriteLine($"&7正在复制&8[&7{Path.GetFileName(file)}&8]",Terminal.MessageType.Debug);
                string relativePath = Path.GetRelativePath(src,file);
                string destPath = Path.Combine(dest,relativePath);
                string? destDirectory = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDirectory) && !Directory.Exists(destDirectory)) {
                    Directory.CreateDirectory(destDirectory);
                }
                if (!isOverwrite && File.Exists(destPath)) {
                    ec.Logger.WriteLine($"&7跳过存在的&8[&7{destPath}&8]",Terminal.MessageType.Debug);
                    continue;
                }
                File.Copy(file,destPath,isOverwrite);
            }
        } else if (File.Exists(src)) {
            if (!Tools.CheckParamLength(args,2,ec)) return null;
            if (filter != null && filter.IsMatch(src)) {
                ec.Logger.WriteLine($"&7忽略&8[&7{src}&8]",Terminal.MessageType.Debug);
                return null;
            }
            dest = args[2];
            if (Directory.Exists(dest) || dest.EndsWith('/') || dest.EndsWith('\\')) {
                dest = Path.Combine(dest,Path.GetFileName(src));
            }
            ec.Logger.WriteLine($"&7正在复制&8[&7{Path.GetFileName(src)}&8]");
            string? destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir)) {
                Directory.CreateDirectory(destDir);
            }
            if (!isOverwrite && File.Exists(dest)) {
                ec.Logger.WriteLine($"&7跳过存在的&8[&7{dest}&8]",Terminal.MessageType.Debug);
                return null;
            }
            File.Copy(src,dest,isOverwrite);
        } else {
            ec.Logger.WriteLine("&c无效的路径",Terminal.MessageType.Error);
        }
        return null;
    }

    public static string? Delete(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&9Del");
        if (!Tools.CheckParamLength(args,1,ec)) return null;
        string target = args[1];
        string? targetRegex = null;
        if (args.Length > 2) {
            targetRegex = args[2];
        }
        Regex? filter = null;
        if (targetRegex != null) {
            try {
                filter = new Regex(targetRegex);
            } catch (Exception e) {
                ec.Logger.WriteLine($"&c解析表达式时遇到问题&8[&7{e.Message}&8]", Terminal.MessageType.Error);
                return null;
            }
        }
        if (Directory.Exists(target)) {
            ec.Logger.WriteLine($"&7正在删除&8[&7{target}&8]");
            if (filter != null) {
                string[] files = Directory.GetFiles(target,"*",SearchOption.AllDirectories);
                foreach (string file in files) {
                    if (filter.IsMatch(file)) {
                        ec.Logger.WriteLine($"&7忽略&8[&7{file}&8]",Terminal.MessageType.Debug);
                        continue;
                    }
                    ec.Logger.WriteLine($"&7正在删除&8[&7{Path.GetFileName(file)}&8]",Terminal.MessageType.Debug);
                    File.Delete(file);
                }
            } else {
                Directory.Delete(target,true);
            }
        } else if (File.Exists(target)) {
            ec.Logger.WriteLine($"&7正在删除&8[&7{Path.GetFileName(target)}&8]");
            File.Delete(target);
        } else {
            ec.Logger.WriteLine("&c无效的路径",Terminal.MessageType.Error);
        }
        return null;
    }

    public static string? Shell(string[] args,LevitateExecutionContext ec) {
        if (!Tools.CheckParamLength(args,1,ec)) return null;
        ec.Logger.WriteLine("&cShell&8>>&r正在启动&8[&7" + args[1] + " " + string.Join(" ",Tools.GetSubGroup(args,2)) + "&8]");
        ProcessStartInfo i = new(args[1]) {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in Tools.GetSubGroup(args,2)) {
            i.ArgumentList.Add(arg);
        }
        using Process? p = Process.Start(i);
        if (p == null) {
            ec.Logger.WriteLine("&cShell&8>>&c启动失败!",Terminal.MessageType.Error);
        } else {
            p.OutputDataReceived += (_, e) => {
                if (e.Data != null) ec.Logger.WriteLine(e.Data.Replace("&", "&&"));
            };
            p.ErrorDataReceived += (_, e) => {
                if (e.Data != null) ec.Logger.WriteLine(e.Data.Replace("&", "&&"), Terminal.MessageType.Warn);
            };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit();
            double elapsedMs = (p.ExitTime - p.StartTime).TotalMilliseconds;
            if (p.ExitCode == 0) {
                ec.Logger.WriteLine($"&cShell&8>>&r执行完成! 耗时&8[&7{elapsedMs}&8]&7ms");
            } else {
                ec.Logger.WriteLine($"&cShell&8>>&e进程以非零退出码结束&8[&c{p.ExitCode}&8] &7耗时&8[&7{elapsedMs}&8]&7ms", Terminal.MessageType.Warn);
            }
        }
        return null;
    }
    
    public static string? Flatten(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&9&oFlatten");
        if (!Tools.CheckParamLength(args,1,ec)) return null;
        if (!Tools.CheckParamLength(args,2,ec)) return null;
        string src = args[1];
        string dest = args[2];
        bool isOverwrite = true;
        string? ignoreRegex = null;
        if (args.Length > 3) {
            if (!Tools.TryGetSub(["true","false"],args,3,ec)) return null;
            isOverwrite = args[3] switch {
                "true" => true,
                "false" => false,
                _ => isOverwrite
            };
            if (args.Length > 4) {
                ignoreRegex = args[4];
            }
        }
        Regex? filter = null;
        if (ignoreRegex != null) {
            try {
                filter = new Regex(ignoreRegex);
            } catch (Exception e) {
                ec.Logger.WriteLine($"&c解析表达式时遇到问题&8[&7{e.Message}&8]", Terminal.MessageType.Error);
                return null;
            }
        }
        if (Directory.Exists(src)) {
            ec.Logger.WriteLine($"&7正在平整&8[&7{src}&8]>[&7{dest}&8]");
            string[] files = Directory.GetFiles(src,"*",SearchOption.AllDirectories);
            foreach (string file in files) {
                if (filter != null && filter.IsMatch(file)) {
                    ec.Logger.WriteLine($"&7忽略&8[&7{file}&8]",Terminal.MessageType.Debug);
                    continue;
                }
                ec.Logger.WriteLine($"&7正在复制&8[&7{Path.GetFileName(file)}&8]",Terminal.MessageType.Debug);
                if (!Directory.Exists(dest)) {
                    Directory.CreateDirectory(dest);
                }
                string destFile = Path.Combine(dest,Path.GetFileName(file));
                if (!isOverwrite && File.Exists(destFile)) {
                    ec.Logger.WriteLine($"&7跳过存在的&8[&7{file}&8]",Terminal.MessageType.Debug);
                    continue;
                }
                File.Copy(file,destFile,isOverwrite);
            }
        } else {
            ec.Logger.WriteLine("&c无效的目录",Terminal.MessageType.Error);
        }
        return null;
    }
    
    public static string? VersionControl(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&e&oVer");
        ShulkerContext sc = ec.ShulkerContext;
        if (!Tools.TryGetSub(["smajor","sminor","sfix","set","get"],args,1,ec.Logger)) return null;
        switch (args[1]) {
            case "smajor":
                sc.ProjectConfig!.Version = Tools.VersionStepper(sc.ProjectConfig!.Version,2);
                ec.Logger.WriteLine($"&a项目版本更新为&8[&7{sc.ProjectConfig!.Version}&8]");
                break;
            case "sminor":
                sc.ProjectConfig!.Version = Tools.VersionStepper(sc.ProjectConfig!.Version,1);
                ec.Logger.WriteLine($"&a项目版本更新为&8[&7{sc.ProjectConfig!.Version}&8]");
                break;
            case "sfix":
                sc.ProjectConfig!.Version = Tools.VersionStepper(sc.ProjectConfig!.Version,0);
                ec.Logger.WriteLine($"&a项目版本更新为&8[&7{sc.ProjectConfig!.Version}&8]");
                break;
            case "set":
                if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
                sc.ProjectConfig!.Version = args[2];
                ec.Logger.WriteLine($"&a已将项目版本修改为&8[&7{args[2]}&8]");
                break;
            case "get":
                if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
                try {
                    return sc.ProjectConfig!.Version.Split('.')[^(Convert.ToInt32(args[2]) + 1)];
                }
                catch(Exception e) {
                    ec.Logger.WriteLine($"&c{e.Message}",Terminal.MessageType.Error);
                    return null;
                }
        }
        ec.EnvVars["project.ver"] = sc.ProjectConfig!.Version;
        return null;
    }

    public static string? NetFile(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&eNetFile");
        LevitateLogger logger = ec.Logger;
        if (!Tools.TryGetSub(["restore","r"],args,1,logger)) return null;
        switch (args[1]) {
            case "restore" or "r":
                string from = Tools.CheckParamLength(args,2) ? args[2] : ec.ShulkerContext.ProjectConfig!.RootPath;
                bool isOutMissing = !Tools.CheckParamLength(args,3);
                string to = !isOutMissing ? args[3] : from;
                NetworkFile.Restore(from,to,logger,isOutMissing);
                break;
        }
        return null;
    }

    public static string? Check(string[] args,LevitateExecutionContext ec) {
        if (!Tools.CheckParamLength(args,1,ec.Logger)) return null;
        if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
        if (args[1] != "true") return null;
        List<string> argsList = args.ToList();
        argsList.RemoveRange(0,2);
        return ec.Interpreter.ExecuteMethod(argsList.ToArray(),ec);
    }

    public static string? PathUtil(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&aPath");
        LevitateLogger logger = ec.Logger;
        if (!Tools.TryGetSub(["remapper","dir","isdir"],args,1,logger)) return null;
        switch (args[1]) {
            case "remapper":
                if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
                if (!Tools.CheckParamLength(args,3,ec.Logger)) return null;
                if (!Tools.CheckParamLength(args,4,ec.Logger)) return null;
                // 2:base 3:target 4:dest
                string relativePath = Path.GetRelativePath(args[2],args[3]);
                string destPath = Path.Combine(args[4],relativePath);
                if (Tools.CheckParamLength(args,5)) {
                    destPath = Path.ChangeExtension(destPath,args[5]);
                }
                return destPath;
            case "dir":
                if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
                return Path.GetDirectoryName(args[2]);
            case "isdir":
                if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
                return Directory.Exists(args[2]) ? "true" : "false";
        }
        return null;
    }

    public static string? ListResolver(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&aList");
        LevitateLogger logger = ec.Logger;
        if (!Tools.TryGetSub(["get","set","add"],args,1,logger)) return null;
        if (!Tools.CheckParamLength(args,2,ec.Logger)) return null;
        if (!Tools.CheckParamLength(args,3,ec.Logger)) return null;
        switch (args[1]) {
            case "get": {
                string[] cache = args[2].Split('|');
                if (!int.TryParse(args[3], out int idx)) {
                    logger.WriteLine($"&c无效的索引&8[&7{args[3]}&8]", Terminal.MessageType.Error);
                    return null;
                }
                if ((uint)idx >= (uint)cache.Length) {
                    logger.WriteLine($"&c索引越界&8[&7{idx}&8]", Terminal.MessageType.Error);
                    return null;
                }
                return cache[idx];
            }
            case "set": {
                if (!Tools.CheckParamLength(args,4,ec.Logger)) return null;
                string[] cache2 = args[2].Split('|');
                if (!int.TryParse(args[3], out int idx)) {
                    logger.WriteLine($"&c无效的索引&8[&7{args[3]}&8]", Terminal.MessageType.Error);
                    return null;
                }
                if ((uint)idx >= (uint)cache2.Length) {
                    logger.WriteLine($"&c索引越界&8[&7{idx}&8]", Terminal.MessageType.Error);
                    return null;
                }
                cache2[idx] = args[4];
                return string.Join('|',cache2);
            }
            case "add": {
                return string.IsNullOrEmpty(args[2]) ? args[3] : $"{args[2]}|{args[3]}";
            }
        }
        return null;
    }

    public static string? RegexResolver(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&cRegex");
        LevitateLogger logger = ec.Logger;
        if (!Tools.CheckParamLength(args,1,ec.Logger)) return null;
        if (!Tools.TryGetSub(["match","replace"],args,2,logger)) return null;
        if (!Tools.CheckParamLength(args,3,ec.Logger)) return null;
        switch (args[2]) {
            case "match":
                return new Regex(args[1]).IsMatch(args[3]) ? "true" : "false";
            case "replace":
                if (!Tools.CheckParamLength(args,4,ec.Logger)) return null;
                return new Regex(args[1]).Replace(args[3],args[4]);
        }
        return null;
    }

    public static string? Not(string[] args,LevitateExecutionContext ec) {
        if (!Tools.CheckParamLength(args,1,ec.Logger)) return null;
        return args[1] switch {
            "true" => "false",
            "false" => "true",
            _ => null
        };
    }

    public static string? InFileReplacer(string[] args,LevitateExecutionContext ec) {
        ec.Logger.AddNode("&7&oIFR");
        if (!Tools.CheckParamLength(args,1,ec.Logger)) return null; //match
        if (!Tools.CheckParamLength(args,2,ec.Logger)) return null; //replace
        if (!Tools.CheckParamLength(args,3,ec.Logger)) return null; //file
        if (!File.Exists(args[3])) {
            ec.Logger.WriteLine("&c文件不存在",Terminal.MessageType.Error);
            return null;
        }
        File.WriteAllText(args[3],File.ReadAllText(args[3]).Replace(args[1],args[2]));
        return null;
    }
}