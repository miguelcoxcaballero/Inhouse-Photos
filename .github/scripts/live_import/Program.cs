using InhousePhotos;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.IO.Compression;
using System.Text;
using System.Security.Cryptography;

static void Check(bool condition, string name)
{
  Console.WriteLine((condition ? "OK " : "FAIL ") + name);
  if (!condition) throw new InvalidOperationException(name);
}
static void Part(string path, params (string filename, byte[] data)[] files)
{
  using var file = ZipFile.Open(path, ZipArchiveMode.Create);
  foreach (var entry in files)
  {
    using var stream = file.CreateEntry(entry.filename).Open();
    stream.Write(entry.data);
  }
}
if (args is ["--drive-scale"])
{
  await LibraryScale.VerifyDrive();
  return;
}
if (args is ["--scale"])
{
  LibraryScale.Verify();
  return;
}
if (args.Length != 3 || Environment.GetEnvironmentVariable("INHOUSE_ISOLATED_IMPORT") != "1" || !int.TryParse(args[0], out var port) || port < 1024 || port > 65535)
  throw new Exception("Use a new disposable Immich instance on a dynamically assigned loopback port");
var address = "http://127.0.0.1:" + port;
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
{
  BaseAddress = new Uri(address),
  Timeout = TimeSpan.FromSeconds(20)
};
var email = "test-photo@inhouse.invalid";
var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(26));
var temp = Directory.CreateTempSubdirectory("photos-live-");
try
{
  using var response = await http.PostAsJsonAsync("api/auth/admin-sign-up", new { email, password, name = "Prueba local" });
  Check(response.IsSuccessStatusCode, "First signup on empty isolated test server (" + (int)response.StatusCode + ")");
  using var session = await http.PostAsJsonAsync("api/auth/login", new { email, password });
  session.EnsureSuccessStatusCode();
  var login = await session.Content.ReadFromJsonAsync<JsonElement>();
  var access = login.GetProperty("accessToken").GetString();
  http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
  Directory.CreateDirectory(Path.Combine(temp.FullName, "albums"));
  var interruptions = new AlbumInterruption();
  using var client = new ImmichImports(address, access, temp.FullName, Path.Combine(temp.FullName, "albums"), () => long.MaxValue, interruptions);
  var status = await client.VerifyAccount(CancellationToken.None);
  Check(status == email, "Local account verified");
  Check(await client.HasPhotos(default) == false, "New empty library never claims to contain photos");
  var original = File.ReadAllBytes(args[1]);
  var a = Path.Combine(temp.FullName, "takeout-20260815T134520Z-1-001.zip");
  var b = Path.Combine(temp.FullName, "takeout-20260815T134520Z-1-002.zip");
  const string folder = "Takeout/Google Fotos/Vacaciones/";
  const string file = "Mar y montaña (1).jpg";
  var metadata = JsonSerializer.SerializeToUtf8Bytes(new
  {
    title = file,
    description = "Mar & arena <brisa> 🦀",
    photoTakenTime = new { timestamp = "1582934400" },
    creationTime = new { timestamp = "1640995200" },
    geoData = new { latitude = 40.4168, longitude = -3.7038, altitude = -7.2 },
    favorited = true,
    people = new[] { new { name = "A" } },
    googlePhotosOrigin = new { mobileUpload = new { deviceType = "ANDROID_PHONE" } }
  });
  var expected = new List<string> { Convert.ToHexString(SHA256.HashData(metadata)) };
  Part(a, (folder + file, original), (folder + "metadata.json", Encoding.UTF8.GetBytes("{\"title\":\"Vacaciones\",\"description\":\"Marzo\"}")),
       ("Takeout/Drive/Google Fotos/privado.jpg", original));
  Part(b, (folder + "Mar y montaña .jpg.supplemental-metadata(1).json", metadata),
       ("Takeout/Google Fotos/Fotos de 2020/" + file, original));
  Part(Path.Combine(temp.FullName, "otro.zip"), ("foto.jpg", original));
  var latest = TakeoutDownloads.Latest(temp.FullName, CancellationToken.None);
  Check(latest.SequenceEqual(new[] { a, b }), "Only the latest Takeout archives in Downloads");
  using var takeout = Takeout.Scan(latest, CancellationToken.None, requirePhotos: true);
  Check(takeout.Photos.Count == 2 && takeout.Matched == 1, "Cross-part sidecar, two copies of the same item");
  var config = new DesktopClient
  {
    client_id = "123-localtest.apps.googleusercontent.com",
    client_secret = "fixture"
  };
  // Start with an emulated Google Drive delivery to the real loopback
  // service. Repeating via local ZIPs must resolve to the same originals.
  using (var source = new TestDrive(latest))
  using (var drive = new GooglePhotos(config, temp.FullName, source, wholeLibrary: true))
  {
    await drive.Connect("test", new string('d', 43), "http://127.0.0.1:9000/", default);
    var batch = await drive.LatestTakeout(default);
    Check(batch.Complete && batch.Files.Length == 2, "Detect the full Takeout set in Drive");
    using var parts = await drive.DownloadTakeout(batch, () => long.MaxValue, null, default);
    using var remote = Takeout.FromDrive(parts.Parts, default);
    Check(remote.Matched == 1 && remote.Photos.Count == 2, "Drive connects media and metadata across ZIPs");
    var report = new ImportReport();
    await client.FromTakeout(remote, report, null, default);
    Check(interruptions.Creates == 1 && interruptions.LostResponses == 3,
      "Recovered missing creation, rename and membership responses without duplicating a private album");
    Check(report.Imported == 1 && report.Duplicates == 1 && report.Failures == 0 && report.Albums == 1,
      "Google Drive delivery created one original and one private album");
    Check(batch.Matches(await drive.LatestTakeout(default)) && source.Reads == 2, "Read-only Drive delivery verified");
    await drive.Finish();
  }
  Check(!Directory.EnumerateFiles(temp.FullName, "*.tmp").Any(), "Temporary Drive ZIPs removed");
  Check(await client.HasPhotos(default) == true, "The first Drive import activates the saved-photos status");
  // A standard Drive for desktop mount can deliver the metadata after the
  // media, without any application OAuth configuration or a pre-existing folder.
  var opened = new DateTime(2026, 8, 15, 13, 44, 0, DateTimeKind.Utc);
  var home = Directory.CreateDirectory(Path.Combine(temp.FullName, "Mi unidad")).FullName;
  var delivery = new MountedTakeout(home, opened, default);
  var target = Directory.CreateDirectory(Path.Combine(home, "Takeout")).FullName;
  File.Copy(b, Path.Combine(target, Path.GetFileName(b)));
  Check(delivery.Ready(opened.AddMinutes(3), default) == null, "Wait for missing first ZIP on a mounted Drive");
  File.Copy(a, Path.Combine(target, Path.GetFileName(a)));
  Check(delivery.Ready(opened.AddMinutes(5), default) == null, "Wait for stable mounted files");
  var ready = delivery.Ready(opened.AddMinutes(8), default);
  using (var mounted = Takeout.Scan(ready, default, requirePhotos: true))
  {
    Check(mounted.Matched == 1 && mounted.Photos.Count == 2 && !delivery.MoreParts(default),
          "Mounted Drive links metadata and ignores files from other products");
    var report = new ImportReport();
    await client.FromTakeout(mounted, report, null, default);
    Check(report.Imported == 0 && report.Duplicates == 2 && report.Failures == 0 && report.Albums == 1 &&
          !delivery.MoreParts(default), "Mounted Drive preserves originals and the album without duplicates");
  }
  var originalsBefore = interruptions.OriginalPosts;
  var checksBefore = interruptions.ContentChecks;
  for (int pass = 1; pass <= 2; pass++)
  {
    var report = new ImportReport();
    await client.FromTakeout(takeout, report, null, CancellationToken.None);
    Console.WriteLine(report.Describe());
    Check(report.Imported == 0 && report.Duplicates == 2 && report.Failures == 0 && report.Albums == 1, "Correct import and album counts for run " + (pass + 1));
  }
  Check(interruptions.ContentChecks > checksBefore && interruptions.OriginalPosts == originalsBefore,
    "Two repeated Takeout imports did not retransmit originals");
  var albums = await http.GetFromJsonAsync<JsonElement>("api/albums");
  Check(albums.GetArrayLength() == 1 && albums[0].GetProperty("albumName").GetString() == "Vacaciones" &&
        !albums[0].GetProperty("shared").GetBoolean() && !albums[0].GetProperty("hasSharedLink").GetBoolean(), "One private album");
  var album = await http.GetFromJsonAsync<JsonElement>("api/albums/" + albums[0].GetProperty("id").GetString());
  Check(album.GetProperty("assetCount").GetInt32() == 1, "One album item after repeated import");
  var id = album.GetProperty("albumThumbnailAssetId").GetString();
  var copy = await http.GetByteArrayAsync("api/assets/" + id + "/original");
  Check(original.SequenceEqual(copy), "Downloaded original equals ZIP bytes");
  JsonElement asset = default;
  for (int attempt = 0; attempt < 120; ++attempt)
  {
    asset = await http.GetFromJsonAsync<JsonElement>("api/assets/" + id);
    if (asset.TryGetProperty("exifInfo", out var info) && info.ValueKind == JsonValueKind.Object
        && info.TryGetProperty("latitude", out var lat) && lat.ValueKind == JsonValueKind.Number) break;
    await Task.Delay(1000);
  }
  Console.WriteLine("Filename = " + asset.GetProperty("originalFileName").GetString());
  Console.WriteLine("Date = " + asset.GetProperty("fileCreatedAt").GetString());
  Console.WriteLine("Favorite = " + asset.GetProperty("isFavorite").GetBoolean());
  var exif = asset.GetProperty("exifInfo");
  foreach (var k in new[] { "description", "latitude", "longitude", "dateTimeOriginal", "timeZone" })
    if (exif.ValueKind == JsonValueKind.Object && exif.TryGetProperty(k, out var field)) Console.WriteLine(k + " = " + field.ToString());
  Check(asset.GetProperty("originalFileName").GetString() == file, "Original Unicode filename");
  Check(asset.GetProperty("isFavorite").GetBoolean(), "Favorite");
  Check(asset.GetProperty("fileCreatedAt").GetDateTimeOffset().ToUnixTimeSeconds() == 1582934400, "Capture timestamp beats export timestamp");
  Check(Math.Abs(exif.GetProperty("latitude").GetDouble() - 40.4168) < 0.00001 && Math.Abs(exif.GetProperty("longitude").GetDouble() + 3.7038) < 0.00001, "GPS");
  Check(exif.GetProperty("description").GetString() == "Mar & arena <brisa> 🦀", "Description and emoji");
  // A deterministic substitute for Google only. The product's GooglePhotos
  // transport, temp file, sidecar, deduplicator and Immich server are real.
  var webp = File.ReadAllBytes(args[2]);
  using var provider = new TestPicker(webp);
  using var picker = new GooglePhotos(config, temp.FullName, provider);
  await picker.Connect("test", new string('s', 43), "http://127.0.0.1:9000/", default);
  await picker.WaitForSelection(default);
  var selection = new ImportReport();
  await picker.Import(client, selection, null, default);
  await picker.Finish();
  Check(selection.Imported == 1 && selection.Failures == 0 && provider.Closed, "Selected item and read-only session cleanup");
  Check(!Directory.EnumerateFiles(temp.FullName, "*.partial").Any(), "Temporary original removed");
  using var search = await http.PostAsJsonAsync("api/search/metadata", new { size = 10 });
  search.EnsureSuccessStatusCode();
  var results = (await search.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assets").GetProperty("items");
  Check(results.GetArrayLength() == 2, "One Takeout photo and one Picker photo");
  var selected = results.EnumerateArray().Single(row => row.GetProperty("originalFileName").GetString() == "Selección.webp");
  Check(selected.GetProperty("fileCreatedAt").GetDateTimeOffset().ToUnixTimeSeconds() == 1612137600,
      "Capture time from selection");
  var remoteCopy = await http.GetByteArrayAsync("api/assets/" + selected.GetProperty("id").GetString() + "/original");
  Check(webp.SequenceEqual(remoteCopy), "Downloaded Picker selection equals fixture bytes");
  if (Environment.GetEnvironmentVariable("INHOUSE_BATCH_FIXTURES") is string fixtures)
    await LibraryBatch.Verify(fixtures, temp.FullName, config, http, client, expected, interruptions);
  // The driver compares the source JSON bytes to what the engine retained
  // after duplicate uploads, indexing and metadata extraction.
  var combined = string.Concat(expected.Order(StringComparer.Ordinal));
  Console.WriteLine("TAKEOUT_DIGEST " + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(combined))));
  Console.WriteLine("Live test passed");
}
finally
{
  temp.Delete(recursive: true);
}

// This handler never makes a remote request. Fail immediately on any attempt
// to write to the user's Google Photos library or request a broader scope.
sealed class TestPicker(byte[] original) : HttpMessageHandler
{
  public bool Closed { get; private set; }
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
  {
    var url = request.RequestUri;
    static HttpResponseMessage Json(object data) => new(System.Net.HttpStatusCode.OK)
    {
      Content = JsonContent.Create(data)
    };
    HttpResponseMessage result;
    if (url.AbsoluteUri == "https://oauth2.googleapis.com/token" && request.Method == HttpMethod.Post)
    {
      result = Json(new { access_token = "fixture", expires_in = 3600, scope = GooglePhotos.Scope });
    }
    else
    {
      if (request.Headers.Authorization?.ToString() != "Bearer fixture")
        throw new Exception("Unexpected authorization header");
      switch ((request.Method.Method, url.Host, url.AbsolutePath))
      {
        case ("POST", "photospicker.googleapis.com", "/v1/sessions"):
          result = Json(new { id = "sample", pickerUri = "https://photos.google.com/picker/sample", mediaItemsSet = true });
          break;
        case ("GET", "photospicker.googleapis.com", "/v1/mediaItems"):
          result = Json(new
          {
            mediaItems = new[] {new {
                        id = "sample-photo", type = "PHOTO", createTime = "2021-02-01T00:00:00Z",
                        mediaFile = new { filename = "Selección.webp", mimeType = "image/webp", baseUrl = "https://lh3.googleusercontent.com/sample" }
                    }}
          });
          break;
        case ("GET", "lh3.googleusercontent.com", "/sample=d"):
          result = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(original) };
          result.Content.Headers.ContentType = new MediaTypeHeaderValue("image/webp");
          break;
        case ("DELETE", "photospicker.googleapis.com", "/v1/sessions/sample"):
          Closed = true;
          result = Json(new { });
          break;
        default:
          throw new InvalidOperationException("Unexpected Google call in import test");
      }
    }
    return Task.FromResult(result);
  }
}


// Only provider replies are simulated. No real cloud account, external calls
// or personal photo data are required for the publisher to verify ingestion.
sealed class TestDrive(string[] paths) : HttpMessageHandler
{
  public int Reads { get; private set; }
  public int Visible { get; set; } = paths.Length;

  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
  {
    token.ThrowIfCancellationRequested();
    var uri = request.RequestUri;
    if (request.Method == HttpMethod.Post && uri.AbsoluteUri == "https://oauth2.googleapis.com/token")
      return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
      {
        Content = JsonContent.Create(new { access_token = "drive-test", scope = GooglePhotos.DriveScope, expires_in = 3600 })
      });
    if (request.Method != HttpMethod.Get || uri.Scheme != "https" || uri.Host != "www.googleapis.com"
        || request.Headers.Authorization?.ToString() != "Bearer drive-test")
      throw new InvalidOperationException("Unexpected Google Drive request");
    if (uri.AbsolutePath == "/drive/v3/files")
    {
      var files = paths.Take(Visible).Select((path, i) => new {
        name = Path.GetFileName(path), id = "part_" + i, version = "1",
        size = new FileInfo(path).Length.ToString(), sha256Checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
        ownedByMe = true, capabilities = new { canDownload = true }
      }).Reverse().ToArray();
      return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(new { files }) });
    }
    for (int i = 0; i < paths.Length; i++)
    {
      if (i >= Visible || uri.PathAndQuery != "/drive/v3/files/part_" + i + "?alt=media") continue;
      Reads++;
      return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(paths[i])) });
    }
    throw new InvalidOperationException("Unexpected archive");
  }
}
