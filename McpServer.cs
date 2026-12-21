using System.Text.Json;
using System.Text.Json.Nodes;

namespace BgWatch;

/// <summary>
/// Serveur MCP de BgWatch (BgWatch.exe --mcp), parlé par les agents IA sur l'entrée et la sortie standard.
/// Il ne fait qu'une chose : déposer dans le dossier des annonces (<see cref="AgentInbox"/>) ce que l'agent annonce.
/// Il n'ouvre aucune connexion réseau et ne lit rien sur le PC ; report_quota dépose un relevé de quota Claude annoncé par l'agent.
/// </summary>
internal static class McpServer
{
    public const string Arg = "--mcp";
    const string DefaultProtocol = "2025-06-18";
    const int MaxPending = 200;

    static string _agent = "Agent";
    static int _counter;

    sealed record Tool(string Name, string Description, JsonObject Schema);

    static JsonObject Obj(params (string, JsonNode?)[] p) { var o = new JsonObject(); foreach (var (k, v) in p) o[k] = v; return o; }
    static JsonObject Str(string desc) => Obj(("type", "string"), ("description", desc));
    static JsonObject Schema(string[] required, params (string, JsonNode?)[] props)
    {
        var pr = new JsonObject(); foreach (var (k, v) in props) pr[k] = v;
        var req = new JsonArray(); foreach (var r in required) req.Add(r);
        return Obj(("type", "object"), ("properties", pr), ("required", req));
    }

    static readonly Tool[] Tools =
    [
        new("task_start",
            "Announce a long piece of work to the user's BgWatch panel (a refactor, a research, a multi-step plan). Returns the task id to use with task_update and task_end. Only for work longer than about a minute.",
            Schema(["title"],
                ("title", Str("Short name of the task, e.g. \"Refactor the settings page\"")),
                ("detail", Str("What is happening right now, one short line")),
                ("project", Str("Project or folder name, if relevant")),
                ("percent", Obj(("type", "number"), ("description", "Progress from 0 to 100, only if you really know it"))))),
        new("task_update",
            "Update a task announced with task_start: progress and/or the line describing the current step.",
            Schema(["id"],
                ("id", Str("Task id returned by task_start")),
                ("percent", Obj(("type", "number"), ("description", "Progress from 0 to 100, only if you really know it"))),
                ("detail", Str("What is happening now, one short line")))),
        new("task_end",
            "Mark a task as finished. Always call it, even on failure.",
            Schema(["id", "status"],
                ("id", Str("Task id returned by task_start")),
                ("status", Obj(("type", "string"), ("enum", new JsonArray("success", "failure", "cancelled")), ("description", "How the task ended"))),
                ("summary", Str("One line result, shown in the history")))),
        new("needs_input",
            "Tell the user you are blocked waiting for their answer or approval, so BgWatch can alert them. Not needed for normal questions asked in the conversation they are watching.",
            Schema(["message"],
                ("message", Str("What you are waiting for, one short line")),
                ("project", Str("Project or folder name, if relevant")))),
        new("report_quota",
            "Report the user's real Claude plan usage to BgWatch so its quota gauges are exact instead of estimated. Only if you are Claude and have a tool that returns the plan limits (for example get_usage in the Claude desktop app): pass its numbers as they are, never guess or estimate them. Do nothing otherwise.",
            Schema([],
                ("five_hour_percent", Obj(("type", "number"), ("description", "Percent used (0-100) of the 5-hour limit"))),
                ("five_hour_resets_at", Str("When the 5-hour limit resets, ISO 8601 (e.g. 2026-12-21T11:30:00Z)")),
                ("weekly_percent", Obj(("type", "number"), ("description", "Percent used (0-100) of the weekly limit, all models"))),
                ("weekly_resets_at", Str("When the weekly limit resets, ISO 8601")),
                ("plan", Str("Plan name, e.g. Pro, Max 5x")))),
    ];

    /// <summary>Boucle principale : une requête JSON-RPC par ligne sur l'entrée standard.</summary>
    public static int Run(TextReader input, TextWriter output)
    {
        string? line;
        while ((line = input.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string? reply = Handle(line);
            if (reply != null) { output.WriteLine(reply); output.Flush(); }
        }
        return 0;
    }

    /// <summary>Traite une requête ; null quand elle n'attend pas de réponse (notification).</summary>
    internal static string? Handle(string line)
    {
        JsonNode? id = null;
        try
        {
            var req = JsonNode.Parse(line) as JsonObject;
            if (req == null) return Error(null, -32600, "Invalid request");
            id = req["id"]?.DeepClone();
            string method = req["method"]?.GetValue<string>() ?? "";
            if (id == null) return null; // notification (ex. notifications/initialized)
            switch (method)
            {
                case "initialize":
                    if (req["params"]?["clientInfo"]?["name"]?.GetValue<string>() is { Length: > 0 } cn) _agent = Pretty(cn);
                    return Result(id, Obj(
                        ("protocolVersion", req["params"]?["protocolVersion"]?.GetValue<string>() ?? DefaultProtocol),
                        ("capabilities", Obj(("tools", new JsonObject()))),
                        ("serverInfo", Obj(("name", "bgwatch"), ("version", AppInfo.VersionText))),
                        ("instructions", "Use these tools to show the user, in the BgWatch panel on their PC, long tasks you run: task_start, task_update, task_end. Use needs_input only when you are blocked waiting for them. Claude only: report_quota passes the plan limits you can read (never guessed) so the quota gauges are exact.")));
                case "ping": return Result(id, new JsonObject());
                case "tools/list":
                {
                    var arr = new JsonArray();
                    foreach (var t in Tools) arr.Add(Obj(("name", t.Name), ("description", t.Description), ("inputSchema", t.Schema.DeepClone())));
                    return Result(id, Obj(("tools", arr)));
                }
                case "tools/call":
                    return Result(id, Call(req["params"]?["name"]?.GetValue<string>() ?? "", req["params"]?["arguments"] as JsonObject ?? new JsonObject()));
                default: return Error(id, -32601, "Method not found");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return Error(id, -32700, "Parse error"); }
    }

    /// <summary>« claude-code » → « Claude Code ».</summary>
    internal static string Pretty(string clientName)
    {
        string s = new string(clientName.Where(c => !char.IsControl(c)).Take(40).ToArray()).Replace('-', ' ').Replace('_', ' ').Trim();
        return s.Length == 0 ? "Agent" : string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    static JsonObject Call(string tool, JsonObject a)
    {
        var r = CallTool(tool, a);
        // Pendant une demande d'actualisation (bouton de la carte Claude), on le rappelle à l'agent dans la réponse de ses annonces.
        if (tool is "task_start" or "task_end" or "needs_input" && r["isError"] == null && QuotaRefresh.Pending(DateTime.UtcNow) != null
            && r["content"] is JsonArray c)
            c.Add(Obj(("type", "text"), ("text", QuotaRefresh.AgentHint)));
        return r;
    }

    static JsonObject CallTool(string tool, JsonObject a)
    {
        string? S(string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        double? Num(string k) => a[k] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        switch (tool)
        {
            case "task_start":
            {
                if (string.IsNullOrWhiteSpace(S("title"))) return Text("title is required", true);
                string id = NewId();
                if (!Drop("start", id, S("title"), S("detail"), Num("percent"), null, S("project"))) return Text("BgWatch inbox is full, try again later", true);
                return Text($"Task announced. id: {id}");
            }
            case "task_update":
                if (string.IsNullOrWhiteSpace(S("id"))) return Text("id is required", true);
                return Drop("update", S("id")!, null, S("detail"), Num("percent"), null, null) ? Text("ok") : Text("BgWatch inbox is full, try again later", true);
            case "task_end":
                if (string.IsNullOrWhiteSpace(S("id"))) return Text("id is required", true);
                return Drop("end", S("id")!, null, S("summary"), null, S("status"), null) ? Text("ok") : Text("BgWatch inbox is full, try again later", true);
            case "needs_input":
                if (string.IsNullOrWhiteSpace(S("message"))) return Text("message is required", true);
                return Drop("needs_input", NewId(), null, S("message"), null, null, S("project")) ? Text("ok") : Text("BgWatch inbox is full, try again later", true);
            case "report_quota":
                return ReportQuota(S("plan"), Num("five_hour_percent"), S("five_hour_resets_at"), Num("weekly_percent"), S("weekly_resets_at"), DateTime.UtcNow);
            default: return Text("Unknown tool " + tool, true);
        }
    }

    /// <summary>Relevé de quota Claude annoncé par l'agent : validé, puis déposé dans la boîte des relevés.</summary>
    internal static JsonObject ReportQuota(string? plan, double? fivePct, string? fiveReset, double? weekPct, string? weekReset, DateTime nowUtc)
    {
        var windows = new List<QuotaReading>();
        if (fivePct is double f) { if (f is < 0 or > 100) return Text("five_hour_percent must be between 0 and 100", true); windows.Add(new QuotaReading("five_hour", f, ParseTime(fiveReset))); }
        if (weekPct is double w) { if (w is < 0 or > 100) return Text("weekly_percent must be between 0 and 100", true); windows.Add(new QuotaReading("seven_day", w, ParseTime(weekReset))); }
        if (windows.Count == 0) return Text("give at least one percentage", true);
        string? p = string.IsNullOrWhiteSpace(plan) ? null : new string(plan.Where(c => !char.IsControl(c)).Take(30).ToArray()).Trim();
        try { QuotaSnapshots.Drop(new QuotaSnapshot("claude", nowUtc, p, "agent", windows.ToArray())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Text("BgWatch could not store the reading", true); }
        QuotaRefresh.Clear();
        return Text("ok");
    }

    static DateTime? ParseTime(string? s) =>
        DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    static string NewId() => DateTime.UtcNow.ToString("HHmmss") + "-" + Environment.ProcessId + "-" + (++_counter);

    /// <summary>Écrit le message (fichier temporaire puis renommage : BgWatch ne lit jamais un fichier à moitié écrit).</summary>
    static bool Drop(string op, string id, string? title, string? detail, double? percent, string? status, string? project)
    {
        try
        {
            Directory.CreateDirectory(AgentInbox.Dir);
            if (Directory.EnumerateFiles(AgentInbox.Dir, "*.json").Take(MaxPending).Count() >= MaxPending) return false;
            var o = Obj(("op", op), ("id", id), ("agent", _agent));
            if (title != null) o["title"] = title;
            if (detail != null) o["detail"] = detail;
            if (percent != null) o["percent"] = percent;
            if (status != null) o["status"] = status;
            if (project != null) o["project"] = project;
            string name = $"{DateTime.UtcNow.Ticks:D19}-{Environment.ProcessId}-{++_counter}";
            string tmp = Path.Combine(AgentInbox.Dir, name + ".tmp");
            File.WriteAllText(tmp, o.ToJsonString());
            File.Move(tmp, Path.Combine(AgentInbox.Dir, name + ".json"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static JsonObject Text(string t, bool error = false)
    {
        var o = Obj(("content", new JsonArray(Obj(("type", "text"), ("text", t)))));
        if (error) o["isError"] = true;
        return o;
    }

    static string Result(JsonNode id, JsonNode result) => Obj(("jsonrpc", "2.0"), ("id", id), ("result", result)).ToJsonString();
    static string Error(JsonNode? id, int code, string message) =>
        Obj(("jsonrpc", "2.0"), ("id", id), ("error", Obj(("code", code), ("message", message)))).ToJsonString();
}
