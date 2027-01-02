using InhousePhotos;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

// Only the index and reader run here. File bodies are unique integer IDs,
// so this can exercise a large collection without network, Docker or media.
// LibraryBatch separately uploads decodable photos and video to Immich.
internal static partial class LibraryScale
{
  const int Count = 100_000;
  const int Parts = 50;
  const long Epoch = 1565000000;
  const string Album = "En el mar";
  static readonly DateTime Now = new(2026, 3, 1, 17, 0, 0, DateTimeKind.Utc);

  static void Check(bool ok, string message)
  {
    if (!ok) throw new InvalidOperationException(message);
  }

  static void Entry(ZipArchive archive, string path, byte[] bytes)
  {
    using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
    stream.Write(bytes);
  }

  static string Name(int id) => (id % 2 == 0 ? "Málaga_" : "málaga_")
    + FormattableString.Invariant($"{id / 2:D6}") + (id / 2 % 3 == 0 ? ".mp4" : ".jpg");

  static void WritePart(string directory, int part, int count = Count, int parts = Parts)
  {
    // Alternate localized roots. Every sidecar is in a different ZIP from
    // its original, including files that wrap into the first part.
    var path = Path.Combine(directory, FormattableString.Invariant($"takeout-20260301T170000Z-001-{part + 1:D3}.zip"));
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    var root = part % 2 == 0 ? "Takeout/Google Photos/Verano/" : "Takeout/Google Fotos/Verano/";
    if (part == 0) Entry(zip, root + "metadata.json", JsonSerializer.SerializeToUtf8Bytes(new { title = Album }));
    for (var i = part; i < count; i += parts)
    {
      Entry(zip, root + Name(i), BitConverter.GetBytes(i));
      var other = (i + 73) % count;
      Entry(zip, root + Name(other) + ".supplemental-metadata.json", JsonSerializer.SerializeToUtf8Bytes(new
      {
        title = Name(other),
        description = "Foto " + other,
        photoTakenTime = new { timestamp = (Epoch + other).ToString(System.Globalization.CultureInfo.InvariantCulture) },
        geoData = new { latitude = 36.72, longitude = -4.42, altitude = 15 },
        favorited = other % 4 == 0,
        archived = other % 11 == 0,
      }));
    }
    Entry(zip, "Takeout/Drive/Google Photos/other.jpg", BitConverter.GetBytes(-1));
  }

  public static void Verify()
  {
    var home = Directory.CreateTempSubdirectory("photos-scale-");
    try
    {
      var watch = new MountedTakeout(home.FullName, Now, default);
      var directory = home.CreateSubdirectory("Takeout").FullName;
      for (var part = Parts - 1; part >= 0; part--)
      {
        WritePart(directory, part);
        if (part == 2)
          Check(watch.Ready(Now.AddMinutes(2), default) == null && watch.Ready(Now.AddMinutes(6), default) == null,
            "Drive accepted a delivery with gaps");
      }
      var arrived = Now.AddMinutes(7);
      Check(watch.Ready(arrived, default) == null && watch.Ready(arrived.AddSeconds(179), default) == null,
        "Drive accepted an unstable delivery");
      var paths = watch.Ready(arrived.AddMinutes(3), default);
      Check(paths?.Length == Parts, "Incomplete delivery");

      using var cancel = new CancellationTokenSource();
      try
      {
        using var cancelled = Takeout.Scan(paths, cancel.Token, n => { if (n >= 10_000) cancel.Cancel(); }, true);
        throw new InvalidOperationException("The cancelled scan returned an index");
      }
      catch (OperationCanceledException) when (cancel.IsCancellationRequested)
      {
        Console.WriteLine("OK gaps, settling time and cancellation during indexing");
      }

      var elapsed = Stopwatch.StartNew();
      using var index = Takeout.Scan(paths, default, requirePhotos: true);
      VerifyIndex(index, Count, Parts, elapsed);
      Check(!watch.MoreParts(default), "The input changed");
    }
    finally
    {
      home.Delete(true);
    }
  }

  static void VerifyIndex(Takeout index, int count, int parts, Stopwatch elapsed)
  {
    Check(index.Photos.Count == count && index.Matched == count && index.Warnings == 0,
      $"Unexpected index of {index.Photos.Count} media, {index.Matched} matches, {index.Warnings} warnings");
    Console.WriteLine($"OK {count} cross-part matches in {parts} ZIPs in {elapsed.ElapsedMilliseconds} ms");
    var seen = new HashSet<int>();
    elapsed.Restart();
    foreach (var file in index.Photos)
    {
      using var stream = file.Open();
      using var reader = new BinaryReader(stream);
      int id = reader.ReadInt32();
      var data = file.Metadata();
      Check(id >= 0 && id < count && seen.Add(id) && file.Name == Name(id) && file.Album?.Title == Album,
        $"Wrong item or album for {id}");
      Check(data.Title == file.Name && data.Description == "Foto " + id && data.Favorite == (id % 4 == 0) &&
        data.Archived == (id % 11 == 0) && data.Taken?.ToUnixTimeSeconds() == Epoch + id &&
        data.Position?.latitude == 36.72 && data.Position?.longitude == -4.42 && data.Position?.altitude == 15 &&
        data.OriginalJson?.Length > 0, $"Wrong sidecar for {id}");
    }
    using var process = Process.GetCurrentProcess();
    Console.WriteLine($"OK read back {seen.Count} unique IDs, dates, GPS, album, flags and descriptions in " +
      $"{elapsed.ElapsedMilliseconds} ms, process peak {process.PeakWorkingSet64 / 1048576} MiB");
  }
}
