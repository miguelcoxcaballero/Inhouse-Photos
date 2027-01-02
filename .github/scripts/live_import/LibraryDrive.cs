using InhousePhotos;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal static partial class LibraryScale
{
  const int DriveParts = 512;
  const int DriveCount = 104_960;
  const int InitialParts = 210;
  const int DelayedPart = 414;
  const int InterruptedPart = 123;

  // Everything returned by this handler is synthetic. Reject any request outside
  // the token exchange, the user's inventory, and media reads from this export.
  sealed class DriveFixture : HttpMessageHandler
  {
    readonly string[] Paths;
    internal readonly DriveArchive[] Inventory;
    internal readonly HashSet<int> Blobs = new();
    internal int MediaCalls, Pages, Rounds, Renewals, Grants, Drops, ResumeAt, ActualResume;
    internal bool Gap = true;

    internal DriveFixture(string[] paths)
    {
      Paths = paths;
      Inventory = Paths.Select((file, i) =>
      {
        var bytes = File.ReadAllBytes(file);
        return new DriveArchive
        {
          name = Path.GetFileName(file),
          id = $"part_{i + 1}",
          size = bytes.Length.ToString(),
          version = "28",
          ownedByMe = true,
          capabilities = new DriveCapabilities { canDownload = true },
          sha256Checksum = Convert.ToHexString(SHA256.HashData(bytes))
        };
      }).ToArray();
    }

    static HttpResponseMessage Reply<T>(T value) => new(HttpStatusCode.OK)
    {
      Content = new ByteArrayContent(ImportJson.Write(value))
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
    {
      var uri = req.RequestUri;
      Check(uri.Scheme == "https" && uri.IsDefaultPort && !uri.Query.Contains("fixture-"), "Unexpected address");
      if (uri.AbsoluteUri == "https://oauth2.googleapis.com/token")
      {
        Check(req.Method == HttpMethod.Post, "Wrong OAuth method");
        var form = await req.Content.ReadAsStringAsync(token);
        bool renew = form.Contains("grant_type=refresh_token");
        if (renew)
        {
          Renewals++;
          Check(form.Contains("refresh_token=fixture-renew"), "Wrong refresh parameters");
        }
        else
        {
          Grants++;
          Check(form.Contains("grant_type=authorization_code") && form.Contains("code_verifier="), "PKCE required");
        }
        return Reply(new GoogleAccess
        {
          access_token = renew ? "fixture-second" : "fixture-first",
          expires_in = renew ? 3600 : 15,
          refresh_token = "fixture-renew",
          scope = GooglePhotos.DriveScope
        });
      }
      Check(req.Method == HttpMethod.Get && uri.Host == "www.googleapis.com" &&
        req.Headers.Authorization?.ToString() == "Bearer fixture-second", "Drive GET only");
      if (uri.AbsolutePath == "/drive/v3/files")
      {
        var query = Uri.UnescapeDataString(uri.Query);
        Check(query.Contains("pageSize=100") && query.Contains("trashed = false and 'me' in owners and name contains 'takeout-'") &&
          query.Contains("spaces=drive") && query.Contains("corpora=user"), "Unexpected Drive inventory filter");
        var page = Regex.Match(query, @"[?&]pageToken=next_(\d+)");
        int first = page.Success ? int.Parse(page.Groups[1].Value) : 0;
        Pages++;
        if (first == 0) Rounds++;
        // Pages arrive in reverse order, with unrelated data at the front.
        // On recheck, more ZIPs have arrived but one in the middle is missing.
        var entries = Inventory.Take(Blobs.Count < InitialParts ? InitialParts : DriveParts)
           .Where(x => !Gap || x.id != $"part_{DelayedPart}").Reverse().ToList();
        entries.Insert(0, new DriveArchive { name = "takeout-20240301T170000Z-001.zip", id = "previous", ownedByMe = true });
        entries.Insert(1, new DriveArchive { name = "takeout-20270301T170000Z-001.zip", id = "bin", ownedByMe = true, trashed = true });
        entries.Insert(2, new DriveArchive { name = "takeout-20280301T170000Z-001.zip", id = "shared", ownedByMe = false });
        return Reply(new DriveList
        {
          files = entries.Skip(first).Take(100).ToArray(),
          nextPageToken = entries.Count > first + 100 ? $"next_{first + 100}" : null
        });
      }
      var media = Regex.Match(uri.AbsolutePath, @"^/drive/v3/files/part_(\d+)$");
      Check(media.Success && uri.Query == "?alt=media", "An unrelated or invalid file was requested");
      int n = int.Parse(media.Groups[1].Value);
      Check(n >= 1 && n <= Paths.Length, "Requested ZIP outside the simulated export");
      var bytes = File.ReadAllBytes(Paths[n - 1]);
      Check(!Blobs.Contains(n), "A finished original part was unnecessarily requested again");
      MediaCalls++;
      // Declare the full length, then drop the response halfway through.
      if (n == InterruptedPart && Drops == 0)
      {
        Drops++;
        ResumeAt = bytes.Length / 2;
        var prefix = new ByteArrayContent(bytes, 0, ResumeAt);
        prefix.Headers.ContentLength = bytes.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = prefix };
      }
      if (n == InterruptedPart)
      {
        ActualResume = checked((int)(req.Headers.Range?.Ranges.Single().From ?? -1));
        Check(ActualResume == ResumeAt && ResumeAt > 0, "A partial copy must resume at the previous byte boundary");
        var remainder = new ByteArrayContent(bytes, ResumeAt, bytes.Length - ResumeAt);
        remainder.Headers.ContentRange = new ContentRangeHeaderValue(ResumeAt, bytes.Length - 1, bytes.Length);
        Blobs.Add(n);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = remainder };
      }
      Check(req.Headers.Range == null, "Unexpected range for an untouched ZIP");
      Blobs.Add(n);
      return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }
  }

  public static async Task VerifyDrive()
  {
    var home = Directory.CreateTempSubdirectory("takeout-drive-scale-");
    try
    {
      var target = Directory.CreateDirectory(Path.Combine(home.FullName, "local"));
      for (int part = 0; part < DriveParts; part++) WritePart(home.FullName, part, DriveCount, DriveParts);
      var paths = Directory.GetFiles(home.FullName, "*.zip").OrderBy(x => x, StringComparer.Ordinal).ToArray();
      var api = new DriveFixture(paths);
      var originalHashes = api.Inventory.Select(x => x.sha256Checksum).ToArray();
      var cfg = new DesktopClient { client_id = "123-test.apps.googleusercontent.com", client_secret = "fixture-unused" };
      using var google = new GooglePhotos(cfg, target.FullName, api, wholeLibrary: true);
      Check(await google.Connect("fixture-code", new string('x', 43), "http://127.0.0.1:9200/", default) == null, "Do not open Picker");
      var candidate = await google.LatestTakeout(default);
      Check(candidate.Complete && candidate.Files.Length == InitialParts, "First batch not identified");
      // Use explicit instants to exercise the quiet period without a real delay.
      var clock = new DriveArrival(null);
      var now = new DateTime(2026, 3, 2, 12, 0, 0, DateTimeKind.Utc);
      Check(!clock.Ready(candidate, now) && !clock.Ready(candidate, now.AddSeconds(179)) &&
        clock.Ready(await google.LatestTakeout(default), now.AddMinutes(3)), "Stability check failed");
      int arrivals = 0;
      async Task<DriveBatch> WaitForRest(DriveBatch fresh, CancellationToken cancel)
      {
        arrivals++;
        Check(fresh.Files.Length == DriveParts - 1 && !fresh.Complete,
          $"An incomplete export must wait for part {DelayedPart}");
        var check = new DriveArrival(fresh, true);
        Check(!check.Ready(fresh, now.AddMinutes(4)) && !check.Ready(fresh, now.AddMinutes(8)), "Missing ZIP was overlooked");
        api.Gap = false;
        var all = await google.LatestTakeout(cancel);
        Check(all.Files.Length == DriveParts && all.Complete && !check.Ready(all, now.AddMinutes(9)) &&
           !check.Ready(all, now.AddMinutes(11)) && check.Ready(await google.LatestTakeout(cancel), now.AddMinutes(12)), "Expanded export must settle from scratch");
        return all;
      }
      long previous = 0;
      int latest = 0;
      var total = api.Inventory.Sum(part => part.Length);
      using (var copies = await google.DownloadTakeout(candidate, () => long.MaxValue, (part, bytes) =>
      {
        Check(part >= latest && bytes >= previous && bytes <= total, "Progress outside transfer");
        latest = part;
        previous = bytes;
      }, default, WaitForRest))
      {
        Check(arrivals == 1 && api.Blobs.Count == DriveParts && copies.Parts.Count() == DriveParts &&
            previous == total && latest == DriveParts && copies.Inventory.Files.Length == DriveParts, "Missing parts or bytes");
        // Two initial inventories of three pages each, then four of six pages.
        Check(api.Grants == 1 && api.Renewals == 1 && api.Rounds == 6 && api.Pages == 30, "Unexpected requests");
        Check(api.Drops == 1 && api.ActualResume == api.ResumeAt && api.MediaCalls == DriveParts + 1, "Did not resume");
        Console.WriteLine($"OK simulated OAuth, {api.Grants} connection, {api.Renewals} renewal, " +
          $"{api.Rounds} inventories in {api.Pages} read-only Drive pages");
        Console.WriteLine($"OK {InitialParts} then {DriveParts} parts, {DelayedPart} delayed, " +
          $"ZIP {InterruptedPart} resumed at byte {api.ResumeAt}, {api.MediaCalls} GETs for {api.Blobs.Count} files, " +
          $"{total} ZIP bytes");
        var elapsed = Stopwatch.StartNew();
        using var index = Takeout.FromDrive(copies.Parts, default);
        VerifyIndex(index, DriveCount, DriveParts, elapsed);
      }
      Check(!Directory.EnumerateFileSystemEntries(target.FullName).Any(), "Leftover temporary ZIPs");
      for (int n = 0; n < DriveParts; n++)
        Check(originalHashes[n] == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths[n]))), "Input changed");
      Console.WriteLine($"OK verified all {DriveParts} input ZIPs unchanged, cleared all temporary copies");
    }
    finally
    {
      home.Delete(true);
    }
  }
}
