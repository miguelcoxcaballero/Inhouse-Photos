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
var password = Environment.GetEnvironmentVariable("INHOUSE_DEMO_PASSWORD") ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(26));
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
  // A tiny private album made exclusively from this product's public gallery.
  var fixture = Environment.GetEnvironmentVariable("INHOUSE_BATCH_FIXTURES");
  var names = new [] {"Cala", "Retrato", "Naranjas", "Paseo", "Pirineos", "Desayuno", "Calle", "Salto", "Prueba de vídeo"};
  var expected = new List<string>();
  var stamps = new Dictionary<string, long>();
  var originals = new Dictionary<string, byte[]>();
  var archive = new List<(string, byte[])>();
  var sidecars = new List<(string, byte[])>();
  const string folder = "Takeout/Google Fotos/Vacaciones/";
  var now = DateTimeOffset.UtcNow.AddMinutes(-5);
  for (int i=0; i<names.Length; i++)
  {
    var suffix = i==8 ? ".mp4" : ".jpg";
    var file = names[i] + suffix;
    var source = File.ReadAllBytes(Path.Combine(fixture, i+suffix));
    long stamp = now.AddDays(-(i / 4)).AddMinutes(-i).ToUnixTimeSeconds();
    var json = JsonSerializer.SerializeToUtf8Bytes(new {
      title = file, description = "Viaje · " + names[i],
      photoTakenTime = new { timestamp = stamp.ToString() },
      creationTime = new { timestamp = now.ToUnixTimeSeconds().ToString() },
      geoData = new { latitude = 40.4168 + i/100.0, longitude = -3.7038, altitude = 620 },
      favorited = i == 1
    });
    archive.Add((folder+file,source));
    sidecars.Add((folder+file+".supplemental-metadata.json",json));
    originals.Add(file,source);
    stamps.Add(file,stamp);
    expected.Add(Convert.ToHexString(SHA256.HashData(json)));
  }
  archive.Add((folder+"metadata.json",Encoding.UTF8.GetBytes("{\"title\":\"Vacaciones\"}")));
  var a = Path.Combine(temp.FullName, "takeout-20260815T134520Z-1-001.zip");
  var b = Path.Combine(temp.FullName, "takeout-20260815T134520Z-1-002.zip");
  Part(a, archive.ToArray());
  Part(b, sidecars.ToArray());
  var latest = TakeoutDownloads.Latest(temp.FullName,CancellationToken.None);
  Check(latest.SequenceEqual(new[]{a,b}), "One multi-part Takeout delivery");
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
    Check(remote.Matched == 9 && remote.Photos.Count == 9, "Drive connects media and metadata across ZIPs");
    var report = new ImportReport();
    await client.FromTakeout(remote, report, null, default);
    Check(interruptions.Creates == 1 && interruptions.LostResponses == 3,
      "Recovered missing creation, rename and membership responses without duplicating a private album");
    Check(report.Imported == 9 && report.Duplicates == 0 && report.Failures == 0 && report.Albums == 1,
      "Google Drive delivery created nine originals and one private album");
    Check(batch.Matches(await drive.LatestTakeout(default)) && source.Reads == 2, "Read-only Drive delivery verified");
    await drive.Finish();
  }
  Check(!Directory.EnumerateFiles(temp.FullName, "*.tmp").Any(), "Temporary Drive ZIPs removed");
  Check(await client.HasPhotos(default) == true, "The first Drive import activates the saved-photos status");
  using var local = Takeout.Scan(latest, default, requirePhotos: true);
  var repeat = new ImportReport();
  await client.FromTakeout(local, repeat, null, default);
  Check(repeat.Imported==0 && repeat.Duplicates==9 && repeat.Failures==0, "Opening both local ZIPs afterwards did not duplicate any photos");
  var albums = await http.GetFromJsonAsync<JsonElement>("api/albums");
  Check(albums.GetArrayLength()==1 && albums[0].GetProperty("albumName").GetString()=="Vacaciones" &&
        !albums[0].GetProperty("shared").GetBoolean() && !albums[0].GetProperty("hasSharedLink").GetBoolean(), "One private album");
  var album = await http.GetFromJsonAsync<JsonElement>("api/albums/" + albums[0].GetProperty("id").GetString());
  Check(album.GetProperty("assetCount").GetInt32()==9,"All nine in the private album");
  var observed = new HashSet<string>();
  using var search = await http.PostAsJsonAsync("api/search/metadata", new {size=20,withExif=true});
  search.EnsureSuccessStatusCode();
  var assets = (await search.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assets").GetProperty("items");
  Check(assets.GetArrayLength()==9,"No additional media in the account");
  foreach (var item in assets.EnumerateArray())
  {
    var id = item.GetProperty("id").GetString();
    var copy=await http.GetByteArrayAsync("api/assets/"+id+"/original");
    JsonElement asset=default;
    for(int attempt=0;attempt<120;attempt++)
    {
      asset=await http.GetFromJsonAsync<JsonElement>("api/assets/"+id);
      if (asset.TryGetProperty("exifInfo",out var info)&&info.ValueKind==JsonValueKind.Object
         && info.TryGetProperty("latitude",out var lat)&&lat.ValueKind==JsonValueKind.Number) break;
      await Task.Delay(1000);
    }
    var file=asset.GetProperty("originalFileName").GetString();
    var exif=asset.GetProperty("exifInfo");
    if(file=="Prueba de vídeo.mp4")
    {
      var playback=await http.GetByteArrayAsync("api/assets/"+id+"/video/playback");
      Check(playback.Length>100, "Video playback response received. Original bytes="+copy.SequenceEqual(playback));
      await File.WriteAllBytesAsync(Path.Combine(fixture,"playback.mp4"),playback);
    }
    int i=Array.IndexOf(names,Path.GetFileNameWithoutExtension(file));
    Check(i>=0 && observed.Add(file) && copy.SequenceEqual(originals[file]) &&
         stamps[file]==asset.GetProperty("fileCreatedAt").GetDateTimeOffset().ToUnixTimeSeconds() &&
         exif.GetProperty("description").GetString()=="Viaje · "+names[i] &&
         Math.Abs(exif.GetProperty("latitude").GetDouble()-(40.4168+i/100.0))<0.00001 &&
         Math.Abs(exif.GetProperty("longitude").GetDouble()+3.7038)<0.00001 &&
         asset.GetProperty("isFavorite").GetBoolean()==(i==1),"Exact original, timestamp, GPS, description and favorite for "+file);
  }
  Check(observed.Count==9 && observed.Contains("Prueba de vídeo.mp4"),"Eight photos and a video match their Takeout originals and sidecars");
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
