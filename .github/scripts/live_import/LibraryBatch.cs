using InhousePhotos;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

internal static class LibraryBatch
{
  const string Title = "Fin de semana 📷";
  const string Root = "Takeout/Google Fotos/" + Title + "/";
  const long FirstTimestamp = 1577898000;

  static void Check(bool ok, string name)
  {
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine("OK " + name);
  }

  static void Entry(ZipArchive archive, string path, byte[] bytes)
  {
    using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
    stream.Write(bytes);
  }

  public static async Task Verify(string media, string scratch, DesktopClient config, HttpClient http, ImmichImports library, List<string> expected, AlbumInterruption traffic)
  {
    var single = Path.Combine(scratch, "Un día.jpg");
    var zipped = Path.Combine(scratch, "Fotos seleccionadas.zip");
    var singleData = File.ReadAllBytes(Path.Combine(media, "sample-210.jpg"));
    var zippedData = File.ReadAllBytes(Path.Combine(media, "sample-211.jpg"));
    File.WriteAllBytes(single, singleData);
    var stampSingle = DateTimeOffset.FromUnixTimeSeconds(FirstTimestamp - 120);
    File.SetLastWriteTimeUtc(single, stampSingle.UtcDateTime);
    using (var zip = ZipFile.Open(zipped, ZipArchiveMode.Create))
      Entry(zip, "Selección/Árbol.jpg", zippedData);
    using (var manual = Takeout.Selection(new[] { single, zipped }, default))
    {
      var local = new ImportReport();
      await library.FromTakeout(manual, local, null, default);
      Check(local.Imported == 2 && local.Completed == 2 && local.Failures == 0 && local.Albums == 0,
        "Only the requested single photo and browser ZIP were imported");
      using var search = await http.PostAsJsonAsync("api/search/metadata", new { size = 20 });
      search.EnsureSuccessStatusCode();
      var files = (await search.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assets").GetProperty("items");
      foreach (var (filename, data) in new[] { ("Un día.jpg", singleData), ("Árbol.jpg", zippedData) })
      {
        var item = files.EnumerateArray().Single(row => row.GetProperty("originalFileName").GetString() == filename);
        if (filename == "Un día.jpg")
          Check(item.GetProperty("fileCreatedAt").GetDateTimeOffset() == stampSingle,
            "An individual download retains its timestamp when no EXIF is available");
        var bytes = await http.GetByteArrayAsync("api/assets/" + item.GetProperty("id").GetString() + "/original");
        Check(data.SequenceEqual(bytes), "Original bytes for " + filename);
      }
    }

    // The library accepts 200 item IDs at a time. Cross the boundary using
    // distinct originals, a second copy, and sidecars in separate parts.
    var originals = new Dictionary<string, (byte[] bytes, long stamp)>();
    var partPaths = Enumerable.Range(1, 4)
      .Select(i => Path.Combine(scratch, "takeout-20261229T115000Z-" + i.ToString("000") + ".zip")).ToArray();
    using (var part1 = ZipFile.Open(partPaths[0], ZipArchiveMode.Create))
    using (var part2 = ZipFile.Open(partPaths[1], ZipArchiveMode.Create))
    using (var part3 = ZipFile.Open(partPaths[2], ZipArchiveMode.Create))
    using (var part4 = ZipFile.Open(partPaths[3], ZipArchiveMode.Create))
    {
      Entry(part4, Root + "metadata.json", JsonSerializer.SerializeToUtf8Bytes(new { title = Title }));
      for (int i = 0; i < 210; i++)
      {
        string filename = i switch {
          0 => "Vídeo de viaje.mp4",
          16 => "Río.jpg",
          17 => "río.jpg",
          _ => $"Montaña {i:000}.jpg"
        };
        var data = File.ReadAllBytes(Path.Combine(media, i == 0 ? "sample.mp4" : $"sample-{i:000}.jpg"));
        var stamp = FirstTimestamp + i * 60;
        originals.Add(filename, (data, stamp));
        Entry(i % 2 == 0 ? part1 : part2, Root + filename, data);
        var sidecar = JsonSerializer.SerializeToUtf8Bytes(new {
          title = filename, description = "Prueba · " + filename,
          photoTakenTime = new { timestamp = stamp.ToString() },
          creationTime = new { timestamp = "1650000000" },
          geoData = new { latitude = i == 17 ? -12.98 : 37.379, longitude = i == 17 ? 15.72 : -5.98, altitude = 9 },
          favorited = i == 0
        });
        expected.Add(Convert.ToHexString(SHA256.HashData(sidecar)));
        Entry(i % 2 == 0 ? part3 : part4, Root + filename + ".supplemental-metadata.json", sidecar);
        if (i == 1) Entry(part2, "Takeout/Google Fotos/Fotos de 2020/" + filename, data);
        if (i == 2) Entry(part3, "Takeout/Drive/Privado/" + filename, data);
      }
    }
    Check(originals.Values.Select(item => Convert.ToHexString(SHA256.HashData(item.bytes))).Distinct().Count() == originals.Count,
      "210 distinct FFmpeg fixtures");
    using var transport = new TestDrive(partPaths) { Visible = 3 };
    using var drive = new GooglePhotos(config, scratch, transport, wholeLibrary: true);
    await drive.Connect("test", new string('t', 43), "http://127.0.0.1:9000/", default);
    var batch = await drive.LatestTakeout(default);
    Check(batch.Complete && batch.Files.Length == 3, "Drive initially shows a contiguous prefix only");
    using (var parts = await drive.DownloadTakeout(batch, () => long.MaxValue, null, default))
    {
      var transfer = new ImmichImports.DriveTransfer(library);
      var partial = new ImportReport();
      using (var export = Takeout.FromDrive(parts.Parts, default))
      {
        Check(export.Photos.Count == 211 && export.Matched == 105, "Half the sidecars are still on their way");
        var cancelled = new ImportReport();
        using var stop = new CancellationTokenSource();
        try
        {
          await library.FromTakeout(export, cancelled, (count, _) => { if (count == 12) stop.Cancel(); }, stop.Token);
          throw new InvalidOperationException("Cancellation ignored");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
          Check(cancelled.Imported == 12 && cancelled.Failures == 0, "Interrupted after 12 original uploads");
        }
        // Google delivers the last ZIP after uploads have started. Re-read
        // the inventory before the first unpaired original is sent.
        async Task<bool> More()
        {
          if (partial.Completed >= export.Matched) transport.Visible = 4;
          return !batch.Matches(await drive.LatestTakeout(default));
        }
        Check(!await library.FromTakeout(export, partial, null, default, transfer, More)
          && partial.Completed == 105 && partial.Failures == 0 && partial.Albums == 0,
          "Fourth ZIP arrived during import. Paused before uploading unpaired originals");
      }
      var updated = await drive.LatestTakeout(default);
      Check(updated.Complete && updated.Includes(batch) && updated.Files.Length == partPaths.Length, "Same export, 4 parts");
      await drive.DownloadTakeout(updated, () => long.MaxValue, null, default, reuse: parts);
      using var joined = Takeout.FromDrive(parts.Parts, default);
      Check(joined.Photos.Count == 211 && joined.Matched == 210, "Cross-part metadata, duplicate and Drive exclusion");
      var report = new ImportReport();
      Check(await library.FromTakeout(joined, report, null, default, transfer,
        async () => !updated.Matches(await drive.LatestTakeout(default))) && transfer.Saved.Count == 211,
        "Reused 105 receipts after joining the last 105 sidecars and album");
      Console.WriteLine(report.Describe());
      Check(report.Imported == 198 && report.Duplicates == 13 && report.Failures == 0 && report.Albums == 1,
        "Resume without duplicating files and add album entries beyond the first 200");
      var sent = traffic.OriginalPosts;
      var queries = traffic.ContentChecks;
      var second = new ImportReport();
      Check(await library.FromTakeout(joined, second, null, default) && second.Duplicates == 211 &&
        second.Failures == 0 && second.Albums == 1 && second.Imported == 0 && second.InTrash == 0 &&
        traffic.OriginalPosts == sent && traffic.ContentChecks > queries && traffic.ContentChecks <= queries + 6,
        "Repeat all 211 entries and private album without sending a single original");
      Check(transport.Reads == 4 && updated.Matches(await drive.LatestTakeout(default)), "Stable Drive archives, one read per part");
    }
    await drive.Finish();
    Check(!Directory.EnumerateFiles(scratch, "*.tmp").Any(), "Large batch released private temp files");
    var albums = await http.GetFromJsonAsync<JsonElement>("api/albums");
    var found = albums.EnumerateArray().Single(a => a.GetProperty("albumName").GetString() == Title);
    var id = found.GetProperty("id").GetString();
    var album = await http.GetFromJsonAsync<JsonElement>("api/albums/" + id);
    Check(album.GetProperty("assetCount").GetInt32() == 210 && !album.GetProperty("shared").GetBoolean()
      && !album.GetProperty("hasSharedLink").GetBoolean(), "One private album with all 210 items");
    // Metadata extraction runs asynchronously in the real server. Wait for
    // every sidecar, then verify a single consistent snapshot of the album.
    JsonElement[] items = [];
    for (int retry = 0; retry < 120; retry++)
    {
      using var result = await http.PostAsJsonAsync("api/search/metadata", new { size = 500, withExif = true });
      result.EnsureSuccessStatusCode();
      var assets = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assets").GetProperty("items");
      items = assets.EnumerateArray().Where(x => originals.ContainsKey(x.GetProperty("originalFileName").GetString())).ToArray();
      if (items.Length == 210 && items.All(item => item.TryGetProperty("exifInfo", out var info)
        && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("latitude", out var lat)
        && lat.ValueKind == JsonValueKind.Number)) break;
      await Task.Delay(2000);
    }
    Check(items.Length == 210 && items.Select(x => x.GetProperty("originalFileName").GetString()).Distinct().Count() == 210,
      "All original names including the video");
    foreach (var asset in items)
    {
      var filename = asset.GetProperty("originalFileName").GetString();
      var key = asset.GetProperty("id").GetString();
      var original = originals[filename];
      var downloaded = await http.GetByteArrayAsync("api/assets/" + key + "/original");
      if (!original.bytes.SequenceEqual(downloaded)) throw new InvalidDataException("Bytes changed " + filename);
      if (asset.GetProperty("fileCreatedAt").GetDateTimeOffset().ToUnixTimeSeconds() != original.stamp)
        throw new InvalidDataException("Timestamp changed " + filename);
      var exif = asset.GetProperty("exifInfo");
      if (exif.GetProperty("description").GetString() != "Prueba · " + filename ||
          Math.Abs(exif.GetProperty("latitude").GetDouble() - (filename == "río.jpg" ? -12.98 : 37.379)) >= .00001 ||
          Math.Abs(exif.GetProperty("longitude").GetDouble() - (filename == "río.jpg" ? 15.72 : -5.98)) >= .00001 ||
          asset.GetProperty("isFavorite").GetBoolean() != filename.EndsWith(".mp4"))
        throw new InvalidDataException("Metadata mismatch " + filename);
    }
    Console.WriteLine("OK Río.jpg and río.jpg retain distinct capture times and GPS across all four ZIPs");
    Console.WriteLine($"OK All {items.Length} originals byte-for-byte, names, dates, GPS, favourites and descriptions");
  }
}
