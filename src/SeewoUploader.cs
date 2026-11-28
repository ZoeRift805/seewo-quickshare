using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SeewoShare;

/// <summary>希沃匿名附件上传客户端。
/// 走 edu.seewo.com 的公开上传策略接口拿 OSS 直传凭证，上传后由回调返回下载地址。
/// 注意：OSS 的表单解析非常严格，字段名必须带双引号，因此这里手写 multipart 序列化。</summary>
public sealed class SeewoUploader
{
    private const string PolicyUrl = "https://edu.seewo.com/api/v2/upload/attachment/public/policy";
    private const string AppName = "PptAssistant";

    private readonly HttpClient _http;

    public SeewoUploader()
    {
        var handler = new HttpClientHandler
        {
            // 上传域名的证书链在部分环境下不完整，这里放行以保证可用
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "SeewoShare/1.0");
    }

    private sealed class PolicyField
    {
        public string key { get; set; } = "";
        public string value { get; set; } = "";
    }

    private sealed class PolicyItem
    {
        public List<PolicyField> formFields { get; set; } = new();
        public string uploadUrl { get; set; } = "";
        public string type { get; set; } = "";
        public int priority { get; set; }
    }

    private sealed class PolicyData
    {
        public List<PolicyItem> policyList { get; set; } = new();
    }

    private sealed class PolicyRoot
    {
        public PolicyData data { get; set; } = new();
        public int error_code { get; set; }
        public string message { get; set; } = "";
    }

    /// <summary>上传单个文件，返回可访问的下载地址。</summary>
    public async Task<UploadResult> UploadAsync(string filePath, IProgress<double>? progress, CancellationToken token)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("文件不存在", filePath);

        var policy = await GetPolicyAsync(token).ConfigureAwait(false);

        // 保持策略里的字段顺序（key 必须存在且以 keyPrefix 开头）
        var ordered = new List<KeyValuePair<string, string>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in policy.formFields)
        {
            if (string.IsNullOrEmpty(f.key) || !seen.Add(f.key)) continue;
            ordered.Add(new KeyValuePair<string, string>(f.key, f.value));
        }

        // 补上原扩展名，便于对方直接识别文件类型
        var ext = Path.GetExtension(filePath);
        if (!string.IsNullOrEmpty(ext))
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].Key == "key" && !ordered[i].Value.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    ordered[i] = new KeyValuePair<string, string>("key", ordered[i].Value + ext);
                    break;
                }
            }
        }

        var boundary = "----SeewoShare" + Guid.NewGuid().ToString("N");
        using var content = new OssFormContent(boundary, ordered, filePath, progress);

        using var response = await _http.PostAsync(policy.uploadUrl, content, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"上传失败 HTTP {(int)response.StatusCode}：{Trim(body)}");

        // OSS 回调成功时返回 {"code":0,"data":{"downloadUrl":...}}
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("data", out var data) && data.TryGetProperty("downloadUrl", out var url))
            {
                return new UploadResult(
                    url.GetString() ?? "",
                    data.TryGetProperty("fileKey", out var fk) ? fk.GetString() ?? "" : "",
                    new FileInfo(filePath).Length,
                    Path.GetFileName(filePath));
            }
            var message = root.TryGetProperty("message", out var m) ? m.GetString() : body;
            throw new InvalidOperationException($"服务端返回异常：{Trim(message ?? body)}");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"无法解析上传响应：{Trim(body)}");
        }
    }

    private async Task<PolicyItem> GetPolicyAsync(CancellationToken token)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        using var request = new HttpRequestMessage(HttpMethod.Get, PolicyUrl);
        request.Headers.TryAddWithoutValidation("x-auth-app", AppName);
        request.Headers.TryAddWithoutValidation("x-auth-timestamp", ts);
        request.Headers.TryAddWithoutValidation("Cookie", $"x-auth-app={AppName}");

        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"获取上传凭证失败 HTTP {(int)response.StatusCode}：{Trim(body)}");

        var root = JsonSerializer.Deserialize<PolicyRoot>(body, JsonOptions);
        var policy = root?.data?.policyList?.OrderBy(p => p.priority).FirstOrDefault();
        if (policy == null || string.IsNullOrEmpty(policy.uploadUrl))
            throw new InvalidOperationException($"上传凭证为空：{Trim(body)}");
        return policy;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "...";
}

public sealed record UploadResult(string DownloadUrl, string FileKey, long Size, string FileName);

/// <summary>严格符合 OSS PostObject 要求的 multipart 内容：
/// 字段名加双引号、CRLF 换行、file 字段必须最后。</summary>
internal sealed class OssFormContent : HttpContent
{
    private readonly string _boundary;
    private readonly List<KeyValuePair<string, string>> _fields;
    private readonly string _filePath;
    private readonly IProgress<double>? _progress;
    private readonly long _fileLength;
    private readonly string _fileName;

    private const string Crlf = "\r\n";

    public OssFormContent(string boundary, List<KeyValuePair<string, string>> fields,
        string filePath, IProgress<double>? progress)
    {
        _boundary = boundary;
        _fields = fields;
        _filePath = filePath;
        _progress = progress;
        _fileLength = new FileInfo(filePath).Length;
        _fileName = Path.GetFileName(filePath);
        Headers.TryAddWithoutValidation("Content-Type", $"multipart/form-data; boundary={boundary}");
    }

    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
    {
        // 1) 普通表单字段
        foreach (var kv in _fields)
        {
            var head = $"--{_boundary}{Crlf}" +
                       $"Content-Disposition: form-data; name=\"{kv.Key}\"{Crlf}{Crlf}";
            var headBytes = Encoding.UTF8.GetBytes(head);
            await stream.WriteAsync(headBytes).ConfigureAwait(false);

            var valueBytes = Encoding.UTF8.GetBytes(kv.Value);
            await stream.WriteAsync(valueBytes).ConfigureAwait(false);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(Crlf)).ConfigureAwait(false);
        }

        // 2) 文件字段（必须最后）
        var fileHead = $"--{_boundary}{Crlf}" +
                       $"Content-Disposition: form-data; name=\"file\"; filename=\"{_fileName}\"{Crlf}" +
                       $"Content-Type: application/octet-stream{Crlf}{Crlf}";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(fileHead)).ConfigureAwait(false);

        await using (var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
        {
            var buffer = new byte[81920];
            long sent = 0;
            int read;
            while ((read = await fs.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                sent += read;
                if (_fileLength > 0) _progress?.Report((double)sent / _fileLength);
            }
        }

        // 3) 结束边界
        var tail = $"{Crlf}--{_boundary}--{Crlf}";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(tail)).ConfigureAwait(false);
    }

    protected override bool TryComputeLength(out long length)
    {
        long total = 0;
        foreach (var kv in _fields)
        {
            total += Encoding.UTF8.GetByteCount(
                $"--{_boundary}{Crlf}Content-Disposition: form-data; name=\"{kv.Key}\"{Crlf}{Crlf}");
            total += Encoding.UTF8.GetByteCount(kv.Value);
            total += Encoding.UTF8.GetByteCount(Crlf);
        }
        total += Encoding.UTF8.GetByteCount(
            $"--{_boundary}{Crlf}Content-Disposition: form-data; name=\"file\"; filename=\"{_fileName}\"{Crlf}" +
            $"Content-Type: application/octet-stream{Crlf}{Crlf}");
        total += _fileLength;
        total += Encoding.UTF8.GetByteCount($"{Crlf}--{_boundary}--{Crlf}");
        length = total;
        return true;
    }
}
