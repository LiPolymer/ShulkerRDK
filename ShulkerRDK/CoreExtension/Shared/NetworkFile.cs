using System.Text.Json;
using ShulkerRDK.Shared;

namespace ShulkerRDK.CoreExtension.Shared;

public class NetworkFile {
    public required string? Sha1 { get; set; }
    public required string Link { get; set; }

    public static void Create(string path, string url, IChainedLikeTerminal? ct = null) {
        const string cache = "./shulker/local/cache/netFile.analyzing";
        string opath = $"{path}.nfm";
        ct?.WriteLine($"&7正在获取文件&8[&7{url}&8]");
        if (!FileDownloader.TryDownloadFile(url,cache)) {
            ct?.WriteLine($"&c获取文件失败&8[&7{url}&8]", Terminal.MessageType.Error);
            return;
        }
        ct?.WriteLine("&7正在分析");
        string sha1 = Tools.GetSha1(cache);
        string cachedTarget = Path.Combine(LocalPath,sha1);
        if (!File.Exists(cachedTarget)) {
            if (!Directory.Exists(LocalPath)) {
                Directory.CreateDirectory(LocalPath);
            }
            ct?.WriteLine("&7正在存入");
            File.Move(cache,cachedTarget);
        } else if (File.Exists(cache)) {
            File.Delete(cache);
        }
        Tools.WriteAllText(opath,JsonSerializer.Serialize(new NetworkFile {
            Sha1 = sha1,
            Link = url
        },Tools.JsonSerializerOptions));
        ct?.WriteLine("&7完成!");
    }
    
    public const string LocalPath = "./shulker/local/netFiles/";
    public static void Restore(string input,string output, IChainedLikeTerminal? ct = null,bool destroySource = false) {
        if (!Directory.Exists(input)) {
            ct?.WriteLine($"&c目录不存在&8[&7{input}&8]", Terminal.MessageType.Error);
            return;
        }
        string[] files = Directory.GetFiles(input,"*.nfm",SearchOption.AllDirectories);
        ct?.WriteLine($"&7正在复原&8[&7{input}&8]");
        foreach (string filePath in files) {
            NetworkFile? file = JsonSerializer.Deserialize<NetworkFile>(File.ReadAllText(filePath));
            if (file == null) continue;
            ct?.WriteLine($"&7正在补全 &8[&7{filePath}&8] {file.Sha1}",Terminal.MessageType.Debug);
            string relativePath = Path.GetRelativePath(input,filePath);
            string destPath = Path.ChangeExtension(Path.Combine(output,relativePath), null)!;
            string? targetDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir)) {
                Directory.CreateDirectory(targetDir);
            }
            if (file.Sha1 != null) {
                if (file.Sha1.Length != 40 || !file.Sha1.All(char.IsAsciiHexDigit)) {
                    ct?.WriteLine($"&c无效的 SHA-1 校验和&8[&7{filePath}&8]", Terminal.MessageType.Error);
                    continue;
                }
                string normalizedSha1 = file.Sha1.ToLowerInvariant();
                string cachedFile = Path.Combine(LocalPath, normalizedSha1);
                if (!File.Exists(cachedFile)) {
                    ct?.WriteLine($"&7正在下载 &8[&7{file.Link}&8]");
                    if (!Directory.Exists(LocalPath)) {
                        Directory.CreateDirectory(LocalPath);
                    }
                    if (!FileDownloader.TryDownloadFile(file.Link,cachedFile)) {
                        ct?.WriteLine($"&c下载失败&8[&7{file.Link}&8]", Terminal.MessageType.Error);
                        continue;
                    }
                    string actualSha1 = Tools.GetSha1(cachedFile);
                    if (!string.Equals(actualSha1, normalizedSha1, StringComparison.OrdinalIgnoreCase)) {
                        File.Delete(cachedFile);
                        ct?.WriteLine($"&c校验和不匹配&8[&7{file.Link}&8]", Terminal.MessageType.Error);
                        continue;
                    }
                }
                File.Copy(cachedFile,destPath,true);
            } else {
                ct?.WriteLine($"&7正在下载 &8[&7{file.Link}&8]");
                if (!FileDownloader.TryDownloadFile(file.Link,destPath)) {
                    ct?.WriteLine($"&c下载失败&8[&7{file.Link}&8]", Terminal.MessageType.Error);
                    continue;
                }
            }
            if (destroySource) File.Delete(filePath);
        }
        ct?.WriteLine("&7完成!");
    }
}
