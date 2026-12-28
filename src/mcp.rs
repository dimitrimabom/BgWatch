//! Serveur MCP de BgWatch (`BgWatch.exe --mcp`), parlé par les agents IA sur l'entrée et la sortie standard.
//! Il dépose dans `~/.bgwatch/agents` ce que l'agent annonce. Aucune connexion réseau, rien n'est lu sur le PC ;
//! `report_quota` dépose un relevé de quota Claude annoncé par l'agent. Portage de `McpServer.cs`.

use std::io::{BufRead, Write};
use std::path::{Path, PathBuf};

use serde_json::{json, Value};

use crate::brain::quota::{QuotaReading, QuotaSnapshot};
use crate::brain::snapshots;

pub const ARG: &str = "--mcp";
const DEFAULT_PROTOCOL: &str = "2025-06-18";
const MAX_PENDING: usize = 200;
const INSTRUCTIONS: &str = "Use these tools to show the user, in the BgWatch panel on their PC, long tasks you run: task_start, task_update, task_end. Use needs_input only when you are blocked waiting for them. Claude only: report_quota passes the plan limits you can read (never guessed) so the quota gauges are exact.";
const AGENT_HINT: &str = "BgWatch: the user asked for a fresh quota reading. If you are Claude and have a tool that returns the plan limits (for example get_usage), call it now and pass its exact numbers to report_quota. Otherwise ignore this.";

pub struct McpServer {
    dir: PathBuf,
    agent: String,
    counter: u32,
}

fn tools() -> Value {
    json!([
        {"name": "task_start",
         "description": "Announce a long piece of work to the user's BgWatch panel (a refactor, a research, a multi-step plan). Returns the task id to use with task_update and task_end. Only for work longer than about a minute.",
         "inputSchema": {"type": "object", "required": ["title"], "properties": {
            "title": {"type": "string", "description": "Short name of the task, e.g. \"Refactor the settings page\""},
            "detail": {"type": "string", "description": "What is happening right now, one short line"},
            "project": {"type": "string", "description": "Project or folder name, if relevant"},
            "percent": {"type": "number", "description": "Progress from 0 to 100, only if you really know it"}}}},
        {"name": "task_update",
         "description": "Update a task announced with task_start: progress and/or the line describing the current step.",
         "inputSchema": {"type": "object", "required": ["id"], "properties": {
            "id": {"type": "string", "description": "Task id returned by task_start"},
            "percent": {"type": "number", "description": "Progress from 0 to 100, only if you really know it"},
            "detail": {"type": "string", "description": "What is happening now, one short line"}}}},
        {"name": "task_end",
         "description": "Mark a task as finished. Always call it, even on failure.",
         "inputSchema": {"type": "object", "required": ["id", "status"], "properties": {
            "id": {"type": "string", "description": "Task id returned by task_start"},
            "status": {"type": "string", "enum": ["success", "failure", "cancelled"], "description": "How the task ended"},
            "summary": {"type": "string", "description": "One line result, shown in the history"}}}},
        {"name": "needs_input",
         "description": "Tell the user you are blocked waiting for their answer or approval, so BgWatch can alert them. Not needed for normal questions asked in the conversation they are watching.",
         "inputSchema": {"type": "object", "required": ["message"], "properties": {
            "message": {"type": "string", "description": "What you are waiting for, one short line"},
            "project": {"type": "string", "description": "Project or folder name, if relevant"}}}},
        {"name": "report_quota",
         "description": "Report the user's real Claude plan usage to BgWatch so its quota gauges are exact instead of estimated. Only if you are Claude and have a tool that returns the plan limits (for example get_usage in the Claude desktop app): pass its numbers as they are, never guess or estimate them. Do nothing otherwise.",
         "inputSchema": {"type": "object", "required": [], "properties": {
            "five_hour_percent": {"type": "number", "description": "Percent used (0-100) of the 5-hour limit"},
            "five_hour_resets_at": {"type": "string", "description": "When the 5-hour limit resets, ISO 8601 (e.g. 2026-12-21T11:30:00Z)"},
            "weekly_percent": {"type": "number", "description": "Percent used (0-100) of the weekly limit, all models"},
            "weekly_resets_at": {"type": "string", "description": "When the weekly limit resets, ISO 8601"},
            "plan": {"type": "string", "description": "Plan name, e.g. Pro, Max 5x"}}}}
    ])
}

/// « claude-code » → « Claude Code ».
pub fn pretty(client: &str) -> String {
    let s: String = client.chars().filter(|c| !c.is_control()).take(40).collect::<String>().replace(['-', '_'], " ");
    let words: Vec<String> = s
        .split_whitespace()
        .map(|w| {
            let mut c = w.chars();
            c.next().map(|f| f.to_uppercase().collect::<String>() + c.as_str()).unwrap_or_default()
        })
        .collect();
    if words.is_empty() { "Agent".into() } else { words.join(" ") }
}

fn text(t: &str, error: bool) -> Value {
    let mut o = json!({"content": [{"type": "text", "text": t}]});
    if error {
        o["isError"] = json!(true);
    }
    o
}

fn result(id: &Value, r: Value) -> String {
    json!({"jsonrpc": "2.0", "id": id, "result": r}).to_string()
}

fn error(id: &Value, code: i32, message: &str) -> String {
    json!({"jsonrpc": "2.0", "id": id, "error": {"code": code, "message": message}}).to_string()
}

fn parse_time(s: Option<&str>) -> Option<i64> {
    snapshots::parse_ts(s?)
}

impl McpServer {
    pub fn new(dir: PathBuf) -> Self {
        Self { dir, agent: "Agent".into(), counter: 0 }
    }

    /// Boucle principale : une requête JSON-RPC par ligne.
    pub fn run(&mut self, input: impl BufRead, mut output: impl Write) {
        for line in input.lines().map_while(Result::ok) {
            if line.trim().is_empty() {
                continue;
            }
            if let Some(reply) = self.handle(&line, now()) {
                let _ = writeln!(output, "{reply}");
                let _ = output.flush();
            }
        }
    }

    /// Traite une requête ; None quand elle n'attend pas de réponse (notification).
    pub fn handle(&mut self, line: &str, now: i64) -> Option<String> {
        let Ok(req) = serde_json::from_str::<Value>(line) else { return Some(error(&Value::Null, -32700, "Parse error")) };
        let Some(obj) = req.as_object() else { return Some(error(&Value::Null, -32600, "Invalid request")) };
        let id = obj.get("id").filter(|i| !i.is_null())?.clone(); // sans id : notification
        let method = obj.get("method").and_then(|m| m.as_str()).unwrap_or("");
        let params = obj.get("params").cloned().unwrap_or(Value::Null);
        Some(match method {
            "initialize" => {
                if let Some(cn) = params["clientInfo"]["name"].as_str().filter(|n| !n.is_empty()) {
                    self.agent = pretty(cn);
                }
                result(
                    &id,
                    json!({
                        "protocolVersion": params["protocolVersion"].as_str().unwrap_or(DEFAULT_PROTOCOL),
                        "capabilities": {"tools": {}},
                        "serverInfo": {"name": "bgwatch", "version": env!("CARGO_PKG_VERSION")},
                        "instructions": INSTRUCTIONS,
                    }),
                )
            }
            "ping" => result(&id, json!({})),
            "tools/list" => result(&id, json!({"tools": tools()})),
            "tools/call" => {
                let name = params["name"].as_str().unwrap_or("");
                let args = params["arguments"].as_object().cloned().unwrap_or_default();
                result(&id, self.call(name, &Value::Object(args), now))
            }
            _ => error(&id, -32601, "Method not found"),
        })
    }

    fn call(&mut self, tool: &str, a: &Value, now: i64) -> Value {
        let mut r = self.call_tool(tool, a, now);
        // Pendant une demande d'actualisation (bouton de la carte Claude), on la rappelle à l'agent.
        if matches!(tool, "task_start" | "task_end" | "needs_input") && r.get("isError").is_none() && refresh_pending(&self.dir, now) {
            if let Some(c) = r["content"].as_array_mut() {
                c.push(json!({"type": "text", "text": AGENT_HINT}));
            }
        }
        r
    }

    fn call_tool(&mut self, tool: &str, a: &Value, now: i64) -> Value {
        let s = |k: &str| a[k].as_str().filter(|x| !x.trim().is_empty()).map(String::from);
        let n = |k: &str| a[k].as_f64();
        const FULL: &str = "BgWatch inbox is full, try again later";
        match tool {
            "task_start" => {
                if s("title").is_none() {
                    return text("title is required", true);
                }
                let id = self.new_id(now);
                if !self.drop("start", &id, s("title"), s("detail"), n("percent"), None, s("project"), now) {
                    return text(FULL, true);
                }
                text(&format!("Task announced. id: {id}"), false)
            }
            "task_update" => {
                let Some(id) = s("id") else { return text("id is required", true) };
                if self.drop("update", &id, None, s("detail"), n("percent"), None, None, now) { text("ok", false) } else { text(FULL, true) }
            }
            "task_end" => {
                let Some(id) = s("id") else { return text("id is required", true) };
                if self.drop("end", &id, None, s("summary"), None, s("status"), None, now) { text("ok", false) } else { text(FULL, true) }
            }
            "needs_input" => {
                if s("message").is_none() {
                    return text("message is required", true);
                }
                let id = self.new_id(now);
                if self.drop("needs_input", &id, None, s("message"), None, None, s("project"), now) { text("ok", false) } else { text(FULL, true) }
            }
            "report_quota" => self.report_quota(s("plan"), n("five_hour_percent"), s("five_hour_resets_at"), n("weekly_percent"), s("weekly_resets_at"), now),
            other => text(&format!("Unknown tool {other}"), true),
        }
    }

    /// Relevé de quota annoncé par l'agent : validé, puis déposé dans la boîte des relevés.
    pub fn report_quota(&self, plan: Option<String>, five: Option<f64>, five_reset: Option<String>, week: Option<f64>, week_reset: Option<String>, now: i64) -> Value {
        let mut windows = Vec::new();
        if let Some(f) = five {
            if !(0.0..=100.0).contains(&f) {
                return text("five_hour_percent must be between 0 and 100", true);
            }
            windows.push(QuotaReading { kind: "five_hour".into(), percent: f, resets_at: parse_time(five_reset.as_deref()) });
        }
        if let Some(w) = week {
            if !(0.0..=100.0).contains(&w) {
                return text("weekly_percent must be between 0 and 100", true);
            }
            windows.push(QuotaReading { kind: "seven_day".into(), percent: w, resets_at: parse_time(week_reset.as_deref()) });
        }
        if windows.is_empty() {
            return text("give at least one percentage", true);
        }
        let plan = plan.map(|p| p.chars().filter(|c| !c.is_control()).take(30).collect::<String>().trim().to_string()).filter(|p| !p.is_empty());
        let snap = QuotaSnapshot { provider: "claude".into(), taken_at: now, plan, source: Some("agent".into()), windows };
        let Some(root) = self.dir.parent() else { return text("BgWatch could not store the reading", true) };
        if snapshots::drop_inbox(root, &snap).is_err() {
            return text("BgWatch could not store the reading", true);
        }
        let _ = std::fs::remove_file(root.join("quota-refresh-request"));
        text("ok", false)
    }

    fn new_id(&mut self, now: i64) -> String {
        self.counter += 1;
        let (h, m, s) = (now % 86400 / 3600, now % 3600 / 60, now % 60);
        format!("{h:02}{m:02}{s:02}-{}-{}", std::process::id(), self.counter)
    }

    /// Écrit le message (fichier temporaire puis renommage : on ne lit jamais un fichier à moitié écrit).
    #[allow(clippy::too_many_arguments)]
    fn drop(&mut self, op: &str, id: &str, title: Option<String>, detail: Option<String>, percent: Option<f64>, status: Option<String>, project: Option<String>, now: i64) -> bool {
        if std::fs::create_dir_all(&self.dir).is_err() {
            return false;
        }
        let pending = std::fs::read_dir(&self.dir).map(|r| r.flatten().filter(|e| e.path().extension().is_some_and(|x| x == "json")).count()).unwrap_or(0);
        if pending >= MAX_PENDING {
            return false;
        }
        let mut o = json!({"op": op, "id": id, "agent": self.agent});
        for (k, v) in [("title", title), ("detail", detail), ("status", status), ("project", project)] {
            if let Some(v) = v {
                o[k] = json!(v);
            }
        }
        if let Some(p) = percent {
            o["percent"] = json!(p);
        }
        self.counter += 1;
        let name = format!("{:019}-{}-{}", now.max(0) as u64 * 10_000_000, std::process::id(), self.counter);
        let tmp = self.dir.join(format!("{name}.tmp"));
        std::fs::write(&tmp, o.to_string()).is_ok() && std::fs::rename(&tmp, self.dir.join(format!("{name}.json"))).is_ok()
    }
}

fn refresh_pending(agents_dir: &Path, now: i64) -> bool {
    let Some(root) = agents_dir.parent() else { return false };
    let Ok(t) = std::fs::read_to_string(root.join("quota-refresh-request")) else { return false };
    snapshots::parse_ts(t.trim()).is_some_and(|at| now - at <= 600 && at <= now + 60)
}

fn now() -> i64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0)
}

/// Point d'entrée de `--mcp`.
pub fn run_stdio() {
    let Some(root) = crate::brain::settings::Settings::default_dir() else { return };
    let mut s = McpServer::new(root.join("agents"));
    s.run(std::io::stdin().lock(), std::io::stdout().lock());
}

#[cfg(test)]
mod tests {
    use super::*;

    fn server(name: &str) -> (McpServer, PathBuf) {
        let root = std::env::temp_dir().join(format!("bgw-mcp-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&root);
        (McpServer::new(root.join("agents")), root)
    }

    fn call(s: &mut McpServer, line: &str) -> Value {
        serde_json::from_str(&s.handle(line, 1_800_000_000).expect("réponse attendue")).unwrap()
    }

    #[test]
    fn the_server_introduces_itself_and_lists_five_tools() {
        let (mut s, _) = server("init");
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","clientInfo":{"name":"claude-code"}}}"#);
        assert_eq!(r["result"]["serverInfo"]["name"], "bgwatch");
        assert_eq!(s.agent, "Claude Code");
        let t = call(&mut s, r#"{"jsonrpc":"2.0","id":2,"method":"tools/list"}"#);
        let names: Vec<&str> = t["result"]["tools"].as_array().unwrap().iter().map(|x| x["name"].as_str().unwrap()).collect();
        assert_eq!(names, ["task_start", "task_update", "task_end", "needs_input", "report_quota"]);
        assert!(s.handle(r#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#, 0).is_none());
        assert_eq!(call(&mut s, r#"{"jsonrpc":"2.0","id":3,"method":"nope"}"#)["error"]["code"], -32601);
    }

    #[test]
    fn task_start_drops_a_message_the_inbox_can_read() {
        let (mut s, root) = server("drop");
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"task_start","arguments":{"title":"Refonte","project":"bgwatch"}}}"#);
        assert!(r["result"]["content"][0]["text"].as_str().unwrap().starts_with("Task announced. id: "));
        let f = std::fs::read_dir(root.join("agents")).unwrap().flatten().next().unwrap().path();
        let ev = crate::brain::agent_inbox::parse(&std::fs::read_to_string(f).unwrap(), 5).unwrap();
        assert_eq!((ev.op.as_str(), ev.title.as_deref(), ev.project.as_deref()), ("start", Some("Refonte"), Some("bgwatch")));
        let _ = std::fs::remove_dir_all(root);
    }

    #[test]
    fn missing_arguments_are_refused() {
        let (mut s, _) = server("args");
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"task_start","arguments":{}}}"#);
        assert_eq!(r["result"]["isError"], true);
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"report_quota","arguments":{"five_hour_percent":120}}}"#);
        assert_eq!(r["result"]["isError"], true);
    }

    #[test]
    fn a_quota_report_lands_in_the_inbox() {
        let (mut s, root) = server("quota");
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"report_quota","arguments":{"five_hour_percent":37.5,"five_hour_resets_at":"2026-12-21T11:30:00Z","plan":"Pro"}}}"#);
        assert_eq!(r["result"]["content"][0]["text"], "ok");
        let list = snapshots::load(&root);
        assert_eq!(list.len(), 1);
        assert_eq!((list[0].windows[0].percent, list[0].source.as_deref()), (37.5, Some("agent")));
        let _ = std::fs::remove_dir_all(root);
    }
}
