using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace PartyHelper.Core;

public sealed class PortalClientStore(string directory, SessionLog log)
{
    private const string DownloadUrl = "https://github.com/gosuda/portal-tunnel/releases/download/v2.8.0/portal-windows-amd64.exe";
    private const string ExpectedSha256 = "6ca198d0242181a4ed9fb3b132a43a601b34db7279a96c0f56fb35c19679e73e";
    private const long ExpectedLength = 26735616;
    private readonly string cacheDirectory = Path.GetFullPath(directory);
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 10,
        UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    // Official v2.8.0 LICENSE, also identical at commit 406effdf23e4101b14eea36bb8f4a408398fd9b4.
    // SHA-256 of the LF UTF-8 original: d97a806b1907fadd59a1c5a0bd82b57b7abe1311a059b957e3c3c578b890d8d3.
    // This is the project's own MIT notice, not a claim to cover every binary dependency.
    private static readonly string LicenseText = """
        MIT License

        Copyright (c) 2025 Go Suda

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.
        """.Replace("\r\n", "\n") + "\n";

    public async Task<string> EnsureAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(cacheDirectory);
        await using var gate = await AcquireLockAsync(token).ConfigureAwait(false);
        await EnsureLicenseAsync(token).ConfigureAwait(false);

        var executable = Path.Combine(cacheDirectory, "portal-v2.8.0-windows-amd64.exe");
        if (await IsVerifiedAsync(executable, token).ConfigureAwait(false)) return executable;

        log.Write("연결", "Portal 연결 도구를 내려받는 중입니다.");
        var pending = executable + "." + Guid.NewGuid().ToString("N") + ".download";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var response = await Http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new IOException("Portal 연결 도구를 내려받지 못했습니다. 잠시 후 다시 시도해 주세요.");
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long length = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    length += read;
                    if (length > ExpectedLength) throw new InvalidDataException("Portal 연결 도구의 파일 확인에 실패했습니다.");
                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
                await output.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            if (!await IsVerifiedAsync(pending, timeout.Token).ConfigureAwait(false))
                throw new InvalidDataException("Portal 연결 도구의 파일 확인에 실패했습니다.");
            timeout.Token.ThrowIfCancellationRequested();
            File.Move(pending, executable, true);
            log.Write("연결", "Portal 연결 도구를 내려받고 확인했습니다.");
            return executable;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new IOException("Portal 연결 도구 다운로드 시간이 초과됐습니다. 다시 시도해 주세요.", error);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Keep this empty lock file: deleting it after unlock can split competing owners.
                return new FileStream(Path.Combine(cacheDirectory, "portal-download.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> IsVerifiedAsync(string file, CancellationToken token)
    {
        try
        {
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (input.Length != ExpectedLength) return false;
            var hash = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
            return Convert.ToHexString(hash).Equals(ExpectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (FileNotFoundException) { return false; }
    }

    private async Task EnsureLicenseAsync(CancellationToken token)
    {
        var file = Path.Combine(cacheDirectory, "LICENSE-portal-v2.8.0.txt");
        if (File.Exists(file) && await File.ReadAllTextAsync(file, token).ConfigureAwait(false) == LicenseText) return;
        var pending = file + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            await File.WriteAllTextAsync(pending, LicenseText, new UTF8Encoding(false), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(pending, file, true);
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
