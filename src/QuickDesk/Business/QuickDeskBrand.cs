using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;

namespace QuickDesk.Business;

/// <summary>A design as QuickDesk shows it (step 16): the cleaned <see cref="DeskBrand"/> and its logo (a checked PNG, null for none).</summary>
public sealed record QuickDeskBrandData(DeskBrand Brand, byte[]? Logo);

/// <summary>
/// Step 16 (docs/thixdesk-plan.md, "QuickDesk holt das Design zur Laufzeit"): the design of the invitation or permanent link in the file name. Where the server lists the feature
/// <c>brand</c>, QuickDesk asks <c>GET /app/api/desk/quick/brand?code=…</c> and then the logo, and keeps both in <c>%TEMP%\QuickDesk-brand\</c> - data only, never code - for a start
/// while the server cannot be reached. Everything is held to the rules again here (<see cref="DeskBrand.Clean"/>; the logo's size, PNG signature and dimensions are checked before
/// anything decodes it). An unknown code (404), a broken answer or a logo that is not a small PNG = no design: QuickDesk looks as always. A design never changes the fixed warnings.
/// </summary>
public static class QuickDeskBrand
{
    /// <summary>The folder of the kept designs under the temp folder.</summary>
    public const string FolderName = "QuickDesk-brand";

    /// <summary>How long QuickDesk waits for the design before it shows its window without one (it is applied when it arrives later).</summary>
    public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(3);

    /// <summary>Kept designs not used for this long go at the next start (like the folders of earlier runs, <see cref="ExtractFolder"/>).</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    /// <summary>Tests: another folder for the kept designs.</summary>
    internal static string? FolderForTests { get; set; }

    public static string Folder => FolderForTests ?? Path.Combine(Path.GetTempPath(), FolderName);

    /// <summary>
    /// At the start, before the window (Program.Main): removes stale kept designs, starts loading the design of <paramref name="target"/> and waits for it at most <paramref name="wait"/>
    /// (<see cref="StartWait"/>). The task is returned either way - the window applies the design now when it is there, else when it arrives (<c>QuickDeskWindow.UseBrand</c>).
    /// </summary>
    public static Task<QuickDeskBrandData?> Begin(QuickDeskName? target, TimeSpan wait, HttpMessageHandler? handler = null)
    {
        if (target?.Code is null)
        {
            return Task.FromResult<QuickDeskBrandData?>(null);
        }

        var loading = Task.Run(async () =>
        {
            RemoveStale(KeptFor);
            return await LoadAsync(target, CancellationToken.None, handler);
        });
        try
        {
            loading.Wait(wait);
        }
        catch (AggregateException)
        {
            // a design that cannot be loaded is no design: the window shows the normal look
        }

        return loading;
    }

    /// <summary>
    /// The design of <paramref name="target"/>'s code: from the server where it lists <c>brand</c>, else - when the server cannot be reached - the kept one; null for none (no code, the server has
    /// no designs, 404, a broken answer, a logo that is not acceptable).
    /// </summary>
    public static async Task<QuickDeskBrandData?> LoadAsync(QuickDeskName target, CancellationToken cancellationToken, HttpMessageHandler? handler = null)
    {
        if (target.Code is not { } code)
        {
            return null;
        }

        using var http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            var info = await http.GetFromJsonAsync<DeskInfo>(Address(target.Server, DeskApi.InfoPath), DeskApi.Json, cancellationToken);
            if (info is not { Api: >= 1 } || info.Features?.Contains(DeskApi.FeatureBrand) != true)
            {
                Forget(target.Server, code);
                return null;
            }

            using var response = await http.GetAsync(Address(target.Server, DeskApi.BrandPath, "code=" + Uri.EscapeDataString(code)), cancellationToken);
            if (response.StatusCode >= HttpStatusCode.InternalServerError)
            {
                return Kept(target.Server, code);
            }

            if (!response.IsSuccessStatusCode)
            {
                // unknown, switched off, blocked or without a design: the normal look, and what was kept for it goes
                Forget(target.Server, code);
                return null;
            }

            var brand = (await response.Content.ReadFromJsonAsync<DeskBrand>(DeskApi.Json, cancellationToken))?.Clean();
            if (brand is null)
            {
                Forget(target.Server, code);
                return null;
            }

            byte[]? logo = null;
            if (brand.Logo is { } logoPath)
            {
                var fetched = await LogoAsync(http, Address(target.Server, logoPath), cancellationToken);
                if (fetched.Refused)
                {
                    // a logo that is not a small PNG: no design at all (normal look)
                    Forget(target.Server, code);
                    return null;
                }

                logo = fetched.Bytes ?? (Kept(target.Server, code) is { } kept && kept.Brand.DesignId == brand.DesignId && kept.Brand.Version == brand.Version ? kept.Logo : null);
            }

            var data = new QuickDeskBrandData(brand, logo);
            Keep(target.Server, code, data);
            return data;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // the server cannot be reached: the design of the last start, if any
            return Kept(target.Server, code);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            Forget(target.Server, code);
            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="bytes"/> may be decoded as the logo: at most <see cref="DeskBrandLimits.LogoMaxBytes"/>, the PNG signature, the IHDR chunk first and a width and height of 1 to
    /// <see cref="DeskBrandLimits.LogoSize"/> pixels. Checked BEFORE anything decodes it.
    /// </summary>
    public static bool IsAcceptableLogo(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > DeskBrandLimits.LogoMaxBytes || bytes.Length < 33 || !bytes[..8].SequenceEqual(DeskBrandLimits.PngSignature))
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(bytes[8..12]) != 13 || !bytes[12..16].SequenceEqual("IHDR"u8))
        {
            return false;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(bytes[16..20]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(bytes[20..24]);
        return width is >= 1 and <= DeskBrandLimits.LogoSize && height is >= 1 and <= DeskBrandLimits.LogoSize;
    }

    /// <summary>The kept design of a code (cleaned and checked again), or null.</summary>
    public static QuickDeskBrandData? Kept(Uri server, string code)
    {
        var (json, png) = Files(server, code);
        try
        {
            if (!File.Exists(json) || new FileInfo(json).Length > 64 * 1024)
            {
                return null;
            }

            var kept = JsonSerializer.Deserialize<KeptBrand>(File.ReadAllBytes(json), DeskApi.Json);
            if (kept is null || kept.Server != Key(server) || kept.Code != code || kept.Brand?.Clean() is not { } brand)
            {
                return null;
            }

            byte[]? logo = null;
            if (brand.Logo is not null && File.Exists(png) && new FileInfo(png).Length <= DeskBrandLimits.LogoMaxBytes)
            {
                var bytes = File.ReadAllBytes(png);
                logo = IsAcceptableLogo(bytes) ? bytes : null;
            }

            File.SetLastWriteTimeUtc(json, DateTime.UtcNow);
            return new QuickDeskBrandData(brand, logo);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Removes kept designs not used for <paramref name="age"/>; what cannot be removed stays. Returns how many files went.</summary>
    public static int RemoveStale(TimeSpan age, DateTime? now = null)
    {
        if (!Directory.Exists(Folder))
        {
            return 0;
        }

        var removed = 0;
        var limit = (now ?? DateTime.UtcNow) - age;
        foreach (var json in Directory.GetFiles(Folder, "*.json"))
        {
            if (File.GetLastWriteTimeUtc(json) > limit)
            {
                continue;
            }

            foreach (var file in new[] { json, Path.ChangeExtension(json, ".png") })
            {
                try
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                        removed++;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // in use: next time
                }
            }
        }

        return removed;
    }

    private static async Task<(byte[]? Bytes, bool Refused)> LogoAsync(HttpClient http, Uri address, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, response.StatusCode < HttpStatusCode.InternalServerError);
            }

            if (response.Content.Headers.ContentLength > DeskBrandLimits.LogoMaxBytes)
            {
                return (null, true);
            }

            // read at most one byte more than allowed: a longer answer is refused without being held whole
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[DeskBrandLimits.LogoMaxBytes + 1];
            var length = 0;
            int read;
            while (length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
            {
                length += read;
            }

            var bytes = buffer.AsSpan(0, length);
            return IsAcceptableLogo(bytes) ? (bytes.ToArray(), false) : (null, true);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            return (null, false);
        }
    }

    private static void Keep(Uri server, string code, QuickDeskBrandData data)
    {
        var (json, png) = Files(server, code);
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(json, JsonSerializer.SerializeToUtf8Bytes(new KeptBrand(Key(server), code, data.Brand), DeskApi.Json));
            if (data.Logo is { } logo)
            {
                File.WriteAllBytes(png, logo);
            }
            else if (File.Exists(png))
            {
                File.Delete(png);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // nothing kept: the next start without the server shows the normal look
        }
    }

    private static void Forget(Uri server, string code)
    {
        var (json, png) = Files(server, code);
        foreach (var file in new[] { json, png })
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // stays until it is stale
            }
        }
    }

    // One pair of files per server and code; the name is a hash, so neither the address nor the code shows in the temp folder.
    private static (string Json, string Png) Files(Uri server, string code)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(server) + "\n" + code)))[..32].ToLowerInvariant();
        return (Path.Combine(Folder, hash + ".json"), Path.Combine(Folder, hash + ".png"));
    }

    private static string Key(Uri server) => server.GetLeftPart(UriPartial.Path).TrimEnd('/').ToLowerInvariant();

    private static Uri Address(Uri server, string path, string query = "") =>
        new UriBuilder(server) { Path = server.AbsolutePath.TrimEnd('/') + path, Query = query }.Uri;

    private sealed record KeptBrand(string Server, string Code, DeskBrand? Brand);
}
