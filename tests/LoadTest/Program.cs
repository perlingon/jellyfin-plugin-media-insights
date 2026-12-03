// Loads the plugin build the way Jellyfin does (own
// AssemblyLoadContext, every dll in the folder), and
// runs both Claude calls against a fake API on localhost.
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;

var pluginDir = Path.GetFullPath(args[0]);
Console.WriteLine($"runtime {Environment.Version}, default STJ {typeof(System.Text.Json.JsonSerializer).Assembly.GetName().Version}");

var listener = new HttpListener();
listener.Prefixes.Add("http://localhost:18080/");
listener.Start();
_ = Task.Run(async () =>
{
    while (true)
    {
        var ctx = await listener.GetContextAsync();
        var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
        string text = body.Contains("Sort each film trivia")
            ? "{\"kinds\":[{\"i\":0,\"kind\":\"hidden_detail\"},{\"i\":1,\"kind\":\"off_screen\"}]}"
            : "{\"skip\":\"\",\"label\":\"\",\"consensus\":\"Critics loved it.\",\"mood\":\"tense and gripping\",\"headsup\":\"\",\"trivia\":[\"The Borg eye lights blink crew names in Morse code.\"],\"awards\":\"Nominated for one Oscar.\"}";
        Console.WriteLine($"fake API got {ctx.Request.HttpMethod} {ctx.Request.Url!.AbsolutePath}, {body.Length} bytes, web_search={body.Contains("web_search_20260209")}");
        var resp = "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-opus-5-5\",\"content\":[{\"type\":\"text\",\"text\":"
            + System.Text.Json.JsonSerializer.Serialize(text)
            + "}],\"stop_reason\":\"end_turn\",\"stop_sequence\":null,\"usage\":{\"input_tokens\":10,\"output_tokens\":10}}";
        var bytes = Encoding.UTF8.GetBytes(resp);
        ctx.Response.ContentType = "application/json";
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }
});
Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "http://localhost:18080");

// Same as Emby.Server.Implementations.Plugins.PluginLoadContext + PluginManager.LoadAssemblies
var alc = new PluginLoadContext(pluginDir);
Assembly? plugin = null;
foreach (var file in Directory.GetFiles(pluginDir, "*.dll", SearchOption.AllDirectories))
{
    var a = alc.LoadFromAssemblyPath(file);
    if (a.GetName().Name == "Jellyfin.Plugin.MediaInsights") plugin = a;
}

foreach (var t in plugin!.GetTypes()) { } // Jellyfin enumerates every type
var stj = alc.Assemblies.FirstOrDefault(a => a.GetName().Name == "System.Text.Json");
Console.WriteLine($"plugin ALC STJ {stj?.GetName().Version}");

Type T(string n) => plugin.GetType("Jellyfin.Plugin.MediaInsights." + n, true)!;
var cfg = Activator.CreateInstance(T("Configuration.PluginConfiguration"))!;
cfg.GetType().GetProperty("ApiKey")!.SetValue(cfg, "test-key");
var loggerType = typeof(NullLogger<>).MakeGenericType(T("Generation.ClaudeWriter"));
var logger = loggerType.GetField("Instance")!.GetValue(null);
var writer = Activator.CreateInstance(T("Generation.ClaudeWriter"), logger)!;

var itemType = T("Generation.TriviaItem");
var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(itemType))!;
foreach (var s in new[] { "The Borg eye lights blink names in Morse code.", "It opened at number one." })
{
    var it = Activator.CreateInstance(itemType)!;
    itemType.GetProperty("Text")!.SetValue(it, s);
    itemType.GetProperty("Interested")!.SetValue(it, 100);
    itemType.GetProperty("Voted")!.SetValue(it, 110);
    list.Add(it);
}

await (Task)writer.GetType().GetMethod("ClassifyAsync")!.Invoke(writer, new object[] { list, cfg, CancellationToken.None })!;
Console.WriteLine("kinds: " + string.Join(", ", list.Cast<object>().Select(i => itemType.GetProperty("Kind")!.GetValue(i))));

var facts = Activator.CreateInstance(T("Generation.TitleFacts"))!;
facts.GetType().GetProperty("Title")!.SetValue(facts, "Star Trek: First Contact");
var task = (Task)writer.GetType().GetMethod("WriteAsync")!.Invoke(writer, new object?[] { facts, list, null, cfg, CancellationToken.None })!;
await task;
var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
var json = System.Text.Json.JsonSerializer.Serialize(result, result.GetType());
Console.WriteLine("insights: " + json);
return json.Contains("\"consensus\":\"Critics loved it.\"") ? 0 : 1;

class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    public PluginLoadContext(string path) : base(true) { _resolver = new AssemblyDependencyResolver(path); }
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var p = _resolver.ResolveAssemblyToPath(assemblyName);
        return p is null ? null : LoadFromAssemblyPath(p);
    }
}
