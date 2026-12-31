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
    using var stream = file.CreateEntry("Takeout/Google Fotos/" + entry.filename).Open();
    stream.Write(entry.data);
  }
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
  using var client = new ImmichImports(address, access, temp.FullName, Path.Combine(temp.FullName, "albums"), () => long.MaxValue);
  var status = await client.VerifyAccount(CancellationToken.None);
  Check(status == email, "Local account verified");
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
    people = new[] { new { name = "A" } }
  });
  Part(a, (folder + file, original), (folder + "metadata.json", Encoding.UTF8.GetBytes("{\"title\":\"Vacaciones\",\"description\":\"Marzo\"}")),
       ("Takeout/Drive/Google Fotos/privado.jpg", original));
  Part(b, (folder + "Mar y montaña .jpg.supplemental-metadata(1).json", metadata),
       ("Takeout/Google Fotos/Fotos de 2020/" + file, original));
  Part(Path.Combine(temp.FullName, "otro.zip"), ("foto.jpg", original));
  var latest = TakeoutDownloads.Latest(temp.FullName, CancellationToken.None);
  Check(latest.SequenceEqual(new[] { a, b }), "Only the latest Takeout archives in Downloads");
  using var takeout = Takeout.Scan(latest, CancellationToken.None, requirePhotos: true);
  Check(takeout.Photos.Count == 2 && takeout.Matched == 1, "Cross-part sidecar, two copies of the same item");
  for (int pass = 0; pass < 2; pass++)
  {
    var report = new ImportReport();
    await client.FromTakeout(takeout, report, null, CancellationToken.None);
    Console.WriteLine(report.Describe());
    Check(report.Imported == 1 - pass && report.Duplicates == 1 + pass && report.Failures == 0 && report.Albums == 1, "Correct import and album counts for run " + (pass + 1));
  }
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
  var config = new DesktopClient
  {
    client_id = "123-localtest.apps.googleusercontent.com",
    client_secret = "fixture"
  };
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
