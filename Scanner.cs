using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BgWatch;

/// <summary>Handle ouvert sur un processus + échantillonnage CPU / mémoire / E/S.</summary>
internal sealed class ProcHandle : IDisposable
{
    public readonly uint Pid;
    public readonly string Name;
    public IntPtr H;
    public readonly long Creation;
    public double CpuPct, IoRate;
    public long Mem;

    string? _cmd;
    bool _cmdLoaded;
    long _lastCpu = -1, _lastTs, _sampledTick = -1;
    ulong _lastIo;

    public ProcHandle(uint pid, string name)
    {
        Pid = pid;
        Name = name;
        H = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_VM_READ | Native.SYNCHRONIZE, false, pid);
        if (H == IntPtr.Zero)
            H = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, pid);
        if (H != IntPtr.Zero && Native.GetProcessTimes(H, out var c, out _, out _, out _)) Creation = c;
    }

    public bool Valid => H != IntPtr.Zero;

    public string CommandLine
    {
        get
        {
            if (!_cmdLoaded) { _cmd = Valid ? Native.GetCommandLine(H) : null; _cmdLoaded = true; }
            return string.IsNullOrWhiteSpace(_cmd) ? Name : _cmd!;
        }
    }

    public void Sample(long tick, long ts)
    {
        if (!Valid || _sampledTick == tick) return;
        _sampledTick = tick;
        long cpu = Native.GetProcessTimes(H, out _, out _, out var k, out var u) ? k + u : 0;
        ulong io = Native.GetProcessIoCounters(H, out var c) ? c.ReadTransferCount + c.WriteTransferCount + c.OtherTransferCount : 0;
        if (Native.K32GetProcessMemoryInfo(H, out var m, (uint)Marshal.SizeOf<Native.PROCESS_MEMORY_COUNTERS>()))
            Mem = (long)m.WorkingSetSize;
        if (_lastCpu >= 0)
        {
            double dt = (ts - _lastTs) / (double)Stopwatch.Frequency;
            if (dt > 0.05)
            {
                CpuPct = Math.Max(0, (cpu - _lastCpu) / 1e7 / dt / Environment.ProcessorCount * 100);
                IoRate = (io >= _lastIo ? io - _lastIo : 0) / dt;
            }
        }
        _lastCpu = cpu; _lastIo = io; _lastTs = ts;
    }

    public void Dispose()
    {
        if (H != IntPtr.Zero) { Native.CloseHandle(H); H = IntPtr.Zero; }
    }
}

/// <summary>
/// Toutes les secondes : repère les shells (PowerShell, cmd, bash…), ce qu'ils exécutent,
/// mesure l'activité et lit l'écran de leur console pour en extraire la progression.
/// </summary>
internal sealed class Scanner
{
    sealed class JobTrack
    {
        public required string Key;
        public IntPtr ExitHandle;
        public JobSnapshot? Last;
        public double SmoothIo;
        public string? OutputFile;
        public int SearchTicks;
        public string? Cwd;
        public bool CwdRead;
        public string? ServerUrl, Label;
        public HookInbox.Event? Described;
        // Pourcentage « faible » (un 45% isolé) : on n'y croit qu'après l'avoir vu changer une fois.
        public double? WeakSeen;
        public bool WeakConfirmed;
        // Détection d'une tâche à l'arrêt (voir Stuck).
        public DateTime? QuietSince, LastTick;
        public string? OutputSig;
        // Ce que la tâche a consommé depuis son départ (2.11).
        public readonly ResourceTrack Res = new();
    }

    sealed class HostState
    {
        public long Creation;
        public long SeenTick;
        public int ActiveStreak, QuietTicks;
        public bool Busy;
        public string? Key, LastText, Title;
        public DateTime Since;
    }

    readonly Dictionary<uint, ProcHandle> _cache = new();
    readonly Dictionary<string, JobTrack> _jobs = new();
    readonly Dictionary<uint, HostState> _hosts = new();
    readonly ClaudeCompat _compat = new();
    readonly DurationHistory _history = new();
    readonly HookInbox _hookInbox = new();
    readonly MissedCommandLog _missed = new();

    /// <summary>Journal des commandes de Claude annoncées mais jamais affichées (réglable).</summary>
    public bool MissedLogEnabled { get => _missed.Enabled; set => _missed.Enabled = value; }

    public void ClearHistory() => _history.Clear();

    /// <summary>Diagnostic (--dump) : évènements du hook reçus et orphelins considérés.</summary>
    internal readonly List<string> Debug = new();
    internal IEnumerable<string> HookDebug => _hookInbox.Seen.Select(e => $"{e.TimeUtc:HH:mm:ss.fff} {e.Command}").Concat(Debug);
    readonly uint _selfPid = (uint)Environment.ProcessId;
    long _tick;

    enum HostKind { Interactive, NonInteractive, Claude }

    public TickResult Tick(bool includeNonInteractive, bool showClaude = true)
    {
        _tick++;
        long ts = Stopwatch.GetTimestamp();
        try { _hookInbox.Poll(); } catch (Exception ex) { Log.Error(ex); }
        var entries = Native.SnapshotProcesses();
        var byPid = new Dictionary<uint, Native.ProcEntry>(entries.Count);
        var kids = new Dictionary<uint, List<Native.ProcEntry>>();
        foreach (var e in entries)
        {
            byPid[e.Pid] = e;
            if (!kids.TryGetValue(e.Ppid, out var l)) kids[e.Ppid] = l = new();
            l.Add(e);
        }

        var seen = new HashSet<uint>();
        ProcHandle Get(Native.ProcEntry e)
        {
            seen.Add(e.Pid);
            if (_cache.TryGetValue(e.Pid, out var p) && p.Name == e.Name) return p;
            p?.Dispose();
            p = new ProcHandle(e.Pid, e.Name);
            _cache[e.Pid] = p;
            return p;
        }

        bool UnderSelf(Native.ProcEntry e)
        {
            var cur = e;
            for (int i = 0; i < 32; i++)
            {
                if (cur.Pid == _selfPid || cur.Ppid == _selfPid) return true;
                if (cur.Ppid == 0 || cur.Ppid == cur.Pid || !byPid.TryGetValue(cur.Ppid, out cur)) return false;
            }
            return false;
        }

        bool UnderClaude(Native.ProcEntry e)
        {
            var cur = e;
            for (int i = 0; i < 32; i++)
            {
                if (cur.Ppid == 0 || cur.Ppid == cur.Pid || !byPid.TryGetValue(cur.Ppid, out cur)) return false;
                if (cur.Name.Equals("claude.exe", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // 1. Les shells « hôtes » : ceux dans lesquels quelqu'un (ou Claude) tape des commandes.
        var hosts = new List<(Native.ProcEntry e, ProcHandle p, HostKind kind)>();
        foreach (var e in entries)
        {
            if (!Shells.IsShell(e.Name) || e.Pid == _selfPid || UnderSelf(e)) continue;
            var p = Get(e);
            if (!p.Valid) continue;
            // Shell lanceur de Claude Code : son enfant est la commande demandée par Claude.
            if (Shells.IsClaudeLauncher(p.CommandLine))
            {
                _compat.NoteLauncher(p.Creation);
                if (showClaude) hosts.Add((e, p, HostKind.Claude));
                continue;
            }
            bool interactive = Shells.IsInteractive(e.Name, p.CommandLine);
            if (interactive) hosts.Add((e, p, HostKind.Interactive));
            else if (includeNonInteractive && !UnderClaude(e))
            {
                bool hasParent = byPid.TryGetValue(e.Ppid, out var pe);
                bool parentIsShell = hasParent && Shells.IsShell(pe.Name);
                if (Shells.IsBrowserHelper(p.CommandLine, hasParent ? pe.Name : null)) continue; // passerelle d'extension
                if (!parentIsShell) hosts.Add((e, p, HostKind.NonInteractive));
            }
        }

        // 2. Ce qu'ils exécutent.
        var current = new Dictionary<string, JobSnapshot>();
        var launcherInfo = new List<string>();
        foreach (var (he, hp, kind) in hosts)
        {
            if (kind == HostKind.Claude)
                launcherInfo.Add($"{Path.GetFileNameWithoutExtension(he.Name)} {(DateTime.UtcNow - DateTime.FromFileTimeUtc(hp.Creation)).TotalSeconds:0} s, {(kids.TryGetValue(he.Pid, out var kk) ? kk.Count : 0)} enfant(s)");
            bool interactive = kind == HostKind.Interactive;
            bool claude = kind == HostKind.Claude;
            int jobCount = 0, launcherChildren = 0;
            if (kids.TryGetValue(he.Pid, out var children))
            {
                foreach (var c in children)
                {
                    if (Shells.IsIgnoredChild(c.Name)) continue;
                    var cp = Get(c);
                    if (!cp.Valid || cp.Creation < hp.Creation) continue;
                    if (Shells.IsBrowserHelper(cp.CommandLine)) continue; // passerelle d'extension de navigateur
                    // Lanceur Claude imbriqué (cmd → powershell, bash → bash) : c'est lui l'hôte, pas une tâche.
                    if (Shells.IsShell(c.Name) && Shells.IsClaudeLauncher(cp.CommandLine)) { launcherChildren++; continue; }
                    if (Shells.IsShell(c.Name) && Shells.IsInteractive(c.Name, cp.CommandLine)) continue;
                    jobCount++;
                    var snap = BuildJob(c, cp, he, hp, kids, Get, ts, claude);
                    current[snap.Key] = snap;
                }
            }

            if (claude && jobCount == 0)
            {
                if (launcherChildren > 0) continue; // simple enveloppe
                // Les shells bash de Claude sont préparés à l'avance et attendent leur commande :
                // sans processus enfant, un bash lanceur est simplement en attente, pas une tâche.
                if (!he.Name.StartsWith("powershell", StringComparison.OrdinalIgnoreCase)
                    && !he.Name.StartsWith("pwsh", StringComparison.OrdinalIgnoreCase)) continue;
                // Commande interne PowerShell lancée par Claude (pas de processus enfant).
                var b = ClaudeBuiltin(he, hp, ts);
                if (b != null) current[b.Key] = b;
                continue;
            }

            if (interactive && jobCount == 0)
            {
                var b = CheckBuiltin(he, hp, ts);
                if (b != null) current[b.Key] = b;
            }
            else if (_hosts.TryGetValue(he.Pid, out var hs))
            {
                hs.Busy = false;
                hs.SeenTick = _tick;
            }
        }

        // 2 bis. Commandes de Claude devenues orphelines (tâche de fond bash dont le shell a déjà quitté) :
        // le hook nous a dit quelle commande partait ; on retrouve le processus par son nom et son heure de départ.
        if (showClaude) AdoptOrphans(entries, byPid, kids, Get, ts, current);

        // 2 ter. Diagnostic : commandes annoncées par Claude, qui tournent, mais qu'on n'affiche pas.
        if (showClaude && _missed.Enabled)
            _missed.Check(_hookInbox.Unassigned,
                entries.Select(x => Path.GetFileNameWithoutExtension(x.Name).ToLowerInvariant()).ToHashSet(),
                launcherInfo.Count == 0 ? "aucun" : string.Join(", ", launcherInfo),
                current.Values.Count(j => j.ShellName == "Claude"));

        // 3. Ce qui vient de se terminer.
        var finished = new List<JobSnapshot>();
        foreach (var key in _jobs.Keys.ToList())
        {
            if (current.ContainsKey(key)) continue;
            var jt = _jobs[key];
            uint? code = null;
            if (jt.ExitHandle != IntPtr.Zero)
            {
                if (Native.GetExitCodeProcess(jt.ExitHandle, out var c) && c != Native.STILL_ACTIVE) code = c;
                Native.CloseHandle(jt.ExitHandle);
            }
            if (jt.Last != null && code == 0 && jt.Last.HistoryKey is string hk)
                _history.Record(hk, DateTime.Now - jt.Last.StartedAt);
            if (jt.Last != null)
            {
                finished.Add(jt.Last with
                {
                    EndedAt = DateTime.Now,
                    ExitCode = code,
                    State = Fmt.StateFromExit(code),
                    CpuPercent = 0,
                    IoBytesPerSec = 0,
                });
            }
            _jobs.Remove(key);
        }

        // 4. Ménage.
        foreach (var pid in _cache.Keys.ToList())
            if (!seen.Contains(pid)) { _cache[pid].Dispose(); _cache.Remove(pid); }
        foreach (var pid in _hosts.Keys.ToList())
            if (_hosts[pid].SeenTick != _tick) _hosts.Remove(pid);

        // 5. Claude a-t-il changé sa façon de lancer les commandes ?
        if (showClaude)
        {
            var claudeLines = entries.Where(e => e.Name.Equals("claude.exe", StringComparison.OrdinalIgnoreCase))
                                     .Select(e => Get(e)).Where(p => p.Valid).Select(p => p.CommandLine).ToList();
            if (claudeLines.Count > 0) _compat.Evaluate(claudeLines);
        }

        return new TickResult(current.Values.OrderBy(j => j.StartedAt).ToList(), finished,
            showClaude ? _compat.State : ClaudeCompatState.Ok, _compat.ClaudeCodeVersion,
            _hookInbox.TakeAttention(), _hookInbox.TakeActiveSessions());
    }

    JobSnapshot BuildJob(Native.ProcEntry c, ProcHandle cp, Native.ProcEntry host, ProcHandle hp,
        Dictionary<uint, List<Native.ProcEntry>> kids, Func<Native.ProcEntry, ProcHandle> get, long ts, bool claude = false)
    {
        string key = $"{c.Pid}:{cp.Creation}";
        if (!_jobs.TryGetValue(key, out var jt))
        {
            jt = new JobTrack
            {
                Key = key,
                ExitHandle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, c.Pid),
            };
            _jobs[key] = jt;
        }

        // Le job + tous ses sous-processus.
        double cpu = 0, io = 0;
        long mem = 0;
        int count = 0;
        var stack = new Stack<(Native.ProcEntry e, ProcHandle p, int depth)>();
        stack.Push((c, cp, 0));
        while (stack.Count > 0)
        {
            var (e, p, d) = stack.Pop();
            p.Sample(_tick, ts);
            cpu += p.CpuPct; io += p.IoRate; mem += p.Mem; count++;
            if (d < 12 && kids.TryGetValue(e.Pid, out var ks))
                foreach (var k in ks)
                {
                    if (Shells.IsIgnoredChild(k.Name)) continue;
                    var kp = get(k);
                    if (kp.Valid && kp.Creation >= p.Creation) stack.Push((k, kp, d + 1));
                }
        }
        jt.SmoothIo = jt.Last == null ? io : jt.SmoothIo * 0.5 + io * 0.5;

        ConsoleTail? tail;
        string shellName;
        string title = Shells.Title(c.Name, cp.CommandLine), commandLine = cp.CommandLine;
        string? historyKey = DurationHistory.KeyFor(title);
        string labelCommand = title;
        bool described = false;
        string? shellExe = null;
        if (!jt.CwdRead) { jt.CwdRead = true; jt.Cwd = Native.GetCurrentDirectory(c.Pid) ?? Native.GetCurrentDirectory(host.Pid); }
        if (claude)
        {
            // Claude écrit la sortie de chaque commande dans un fichier .output.
            // Référence : le démarrage de la commande elle-même (le shell bash a pu être préparé bien avant).
            tail = ClaudeTail(jt, cp.Creation);
            shellName = "Claude";
            // Avec le hook installé : la description que Claude donne à sa commande.
            if (_hookInbox.Match($"{host.Pid}:{hp.Creation}", cp.Creation, c.Name) is { } ev)
            {
                // Le shell peut quitter avant la commande (tâche de fond bash) : la description suit le processus.
                if (!_adopted.ContainsKey(c.Pid)) _known[c.Pid] = (cp.Creation, ev);
                title = Clip(ev.Description ?? FirstLine(ev.Command));
                commandLine = ev.Command;
                labelCommand = ev.Command;
                shellExe = host.Name;
                described = ev.Description != null;
                if (ev.Cwd != null) jt.Cwd = ev.Cwd;
                if (ev.Project is string proj) shellName = "Claude · " + proj;
            }
        }
        else
        {
            tail = ConsoleReader.Read(c.Pid) ?? ConsoleReader.Read(host.Pid);
            shellName = Shells.Pretty(host.Name);
            // Commande de Claude détachée de lui : on retrouve quand même le nom qu'il lui a donné.
            if (!Shells.IsInteractive(host.Name, hp.CommandLine))
            {
                jt.Described ??= _hookInbox.Describe(title, jt.Cwd, DateTime.FromFileTimeUtc(cp.Creation));
                if (jt.Described is { Description: string d } ev)
                {
                    title = Clip(d);
                    described = true;
                    if (ev.Project is string proj) shellName = "Claude · " + proj;
                }
            }
        }

        var snap = new JobSnapshot
        {
            Key = key,
            Pid = c.Pid,
            Title = title,
            HistoryKey = historyKey,
            LabelCommand = labelCommand,
            HasDescription = described,
            ShellExe = shellExe,
            Cwd = jt.Cwd,
            CommandLine = commandLine,
            ExeName = c.Name,
            ShellName = shellName,
            FromClaude = claude,
            OutputFile = jt.OutputFile,
            StartedAt = DateTime.FromFileTimeUtc(cp.Creation).ToLocalTime(),
            CpuPercent = cpu,
            MemoryBytes = mem,
            IoBytesPerSec = jt.SmoothIo,
            ProcessCount = count,
        };
        return Finish(jt, snap, tail);
    }

    readonly Dictionary<uint, (long Creation, HookInbox.Event Event)> _adopted = new();
    readonly Dictionary<uint, (long Creation, HookInbox.Event Event)> _known = new();

    void AdoptOrphans(List<Native.ProcEntry> entries, Dictionary<uint, Native.ProcEntry> byPid,
        Dictionary<uint, List<Native.ProcEntry>> kids, Func<Native.ProcEntry, ProcHandle> get, long ts,
        Dictionary<string, JobSnapshot> current)
    {
        // Rattacher les nouveaux orphelins à un évènement du hook encore libre.
        var now = DateTime.UtcNow;
        // Processus déjà vus sous leur shell, devenus orphelins : on garde leur description.
        foreach (var (pid, k) in _known.ToList())
        {
            if (!byPid.TryGetValue(pid, out var ke)) { _known.Remove(pid); continue; }
            if (byPid.ContainsKey(ke.Ppid)) continue; // toujours sous son shell : suivi normalement
            var kp = get(ke);
            if (kp.Valid && kp.Creation == k.Creation && !current.ContainsKey($"{pid}:{kp.Creation}"))
            {
                _hookInbox.Assign($"{pid}:{kp.Creation}", k.Event);
                _adopted[pid] = k;
            }
            _known.Remove(pid);
        }

        bool UnderTrackedJob(Native.ProcEntry e) => UnderTrackedJobCore(e.Pid,
            pid => byPid.TryGetValue(pid, out var x) && byPid.ContainsKey(x.Ppid) ? x.Ppid : null,
            pid => byPid.TryGetValue(pid, out var a) && get(a) is { Valid: true } ap && current.ContainsKey($"{pid}:{ap.Creation}"));

        var pending = _hookInbox.Unassigned.Where(e => now - e.TimeUtc > TimeSpan.FromSeconds(2)).ToList();
        if (pending.Count > 0)
            foreach (var e in entries)
            {
                // Orphelin, ou enfant d'un shell que BgWatch ne reconnaît pas comme lanceur de Claude
                // (journal du 23-24/12 : dans 3 cas sur 4 aucun lanceur n'était visible). Le hook confirme plus bas.
                bool parentExists = byPid.TryGetValue(e.Ppid, out var parentEntry);
                if (_adopted.ContainsKey(e.Pid) || !CanAdopt(parentExists, parentExists && Shells.IsShell(parentEntry.Name))
                    || Shells.IsShell(e.Name) || Shells.IsIgnoredChild(e.Name) || e.Pid == _selfPid) continue;
                var p = get(e);
                if (!p.Valid || current.ContainsKey($"{e.Pid}:{p.Creation}")) continue;
                if (parentExists && UnderTrackedJob(e)) continue; // déjà affiché par la tâche de son ancêtre
                var created = DateTime.FromFileTimeUtc(p.Creation);
                string exe = Path.GetFileNameWithoutExtension(e.Name);
                var ev = pending.FirstOrDefault(h => (created - h.TimeUtc).TotalSeconds is >= -1 and <= 8
                                                     && CommandWords(h.Command).Contains(exe, StringComparer.OrdinalIgnoreCase));
                if (ev == null) continue;
                pending.Remove(ev);
                _hookInbox.Assign($"{e.Pid}:{p.Creation}", ev);
                _adopted[e.Pid] = (p.Creation, ev);
            }

        foreach (var (pid, (creation, _)) in _adopted.ToList())
        {
            if (!byPid.TryGetValue(pid, out var e)) { _adopted.Remove(pid); continue; }
            var p = get(e);
            if (!p.Valid || p.Creation != creation) { _adopted.Remove(pid); continue; }
            var snap = BuildJob(e, p, e, p, kids, get, ts, claude: true);
            current[snap.Key] = snap;
        }
    }

    /// <summary>
    /// Un processus peut être rattaché à une commande annoncée par Claude s'il est orphelin
    /// ou si son parent est un shell (que BgWatch n'a pas reconnu comme lanceur de Claude).
    /// Sous un autre programme (npm → node), c'est une suite de la tâche du parent : on n'y touche pas.
    /// </summary>
    internal static bool CanAdopt(bool parentExists, bool parentIsShell) => !parentExists || parentIsShell;

    /// <summary>Un ancêtre de ce processus est déjà une tâche affichée.</summary>
    internal static bool UnderTrackedJobCore(uint pid, Func<uint, uint?> parentOf, Func<uint, bool> isTracked)
    {
        uint? cur = parentOf(pid);
        for (int i = 0; i < 16 && cur is uint c && c != 0; i++)
        {
            if (isTracked(c)) return true;
            cur = parentOf(c);
        }
        return false;
    }

    /// <summary>Premier mot de chaque commande d'une ligne (« sleep 40; python x.py | tee » → sleep, python, tee).</summary>
    internal static IEnumerable<string> CommandWords(string command) =>
        System.Text.RegularExpressions.Regex.Split(command, @"[;&|\n]+|\$\(")
            .Select(seg => seg.Trim().Split(' ', 2)[0].Trim('(', '"', '\''))
            .Where(w => w.Length > 0)
            .Select(w => Path.GetFileNameWithoutExtension(w.Replace('/', '\\')));

    internal static string FirstLine(string s) => s.Split('\n', 2)[0].Trim();
    internal static string Clip(string s) => s.Length > 90 ? s[..89] + "…" : s;

    /// <param name="startFileTime">Démarrage de la commande : son fichier .output est créé juste avant.</param>
    ConsoleTail? ClaudeTail(JobTrack jt, long startFileTime)
    {
        // On cherche le fichier pendant les 10 premières secondes de la tâche.
        if (jt.OutputFile == null && jt.SearchTicks < 10)
        {
            jt.SearchTicks++;
            var taken = _jobs.Values.Select(j => j.OutputFile).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            jt.OutputFile = ClaudeTasks.FindOutput(startFileTime, taken);
            if (jt.OutputFile != null) _compat.NoteJobOutput(found: true);
            else if (jt.SearchTicks == 10) _compat.NoteJobOutput(found: false);
        }
        return jt.OutputFile != null ? ClaudeTasks.ReadTail(jt.OutputFile) : null;
    }

    /// <summary>
    /// Dernières retouches communes à toutes les tâches : progression lue à l'écran (en se méfiant des « 45% » isolés),
    /// sinon estimation d'après la durée habituelle, et dernières lignes affichées (pour l'historique en cas d'échec).
    /// </summary>
    JobSnapshot Finish(JobTrack jt, JobSnapshot snap, ConsoleTail? tail)
    {
        snap = Secrets.Redact(snap); // mots de passe et jetons masqués avant tout usage
        var lab = Labeler.Label(snap.LabelCommand, snap.Cwd, tail?.Lines);
        var p = tail != null ? ProgressParser.Parse(tail, lab.Tool) : null;
        jt.ServerUrl ??= lab.ServerUrl;            // l'adresse s'affiche une fois au démarrage du serveur : on la garde
        jt.Label = lab.Label ?? jt.Label;

        if (p?.Percent is double v && !p.Strong && !jt.WeakConfirmed)
        {
            if (jt.WeakSeen is double seen && Math.Abs(seen - v) > 0.01) jt.WeakConfirmed = true;
            else { jt.WeakSeen = v; p = p with { Percent = null }; }
        }

        // Un serveur tourne jusqu'à ce qu'on l'arrête : pas d'estimation de durée.
        if (p?.Percent == null && jt.ServerUrl == null && snap.HistoryKey is string key && _history.Typical(key) is TimeSpan typical)
        {
            var elapsed = DateTime.Now - snap.StartedAt;
            double pct = elapsed / typical * 100;
            p ??= new ProgressInfo(null, null, null, null);
            p = pct <= 97
                ? p with { Percent = pct, Estimated = true, Eta = p.Eta ?? "≈ " + Fmt.Duration(typical - elapsed) }
                : p with { Eta = L.T("plus long que d'habitude", "longer than usual"), Estimated = true };
        }

        string[]? last = tail?.Lines.Take(Math.Min(tail.Lines.Length, tail.CursorIndex + 3))
            .Where(l => !string.IsNullOrWhiteSpace(l) && !ProgressParser.IsPrompt(l)).TakeLast(4).ToArray();

        // Rien ne bouge : ni CPU, ni disque, ni nouvelle ligne. (Le pourcentage estimé avance seul : on l'ignore.)
        string sig = string.Join("\n", last ?? []) + "|" + (p is { Estimated: false } ? p.Percent : null);
        var now = DateTime.Now;
        jt.Res.Add(snap.CpuPercent, snap.MemoryBytes, snap.IoBytesPerSec, jt.LastTick is DateTime prev ? (now - prev).TotalSeconds : 1);
        jt.QuietSince = Stuck.Track(jt.QuietSince, Stuck.IsQuiet(snap.CpuPercent, snap.IoBytesPerSec), sig != jt.OutputSig, now, jt.LastTick);
        jt.OutputSig = sig;
        jt.LastTick = now;

        snap = snap with
        {
            IdleSince = jt.QuietSince,
            PeakMemoryBytes = jt.Res.PeakMemory,
            AvgCpuPercent = jt.Res.AverageCpu,
            IoTotalBytes = (long)jt.Res.IoTotalBytes,
            Progress = p,
            LastLines = last is { Length: > 0 } ? last : jt.Last?.LastLines,
            Label = jt.Label,
            ServerUrl = jt.ServerUrl,
        };
        snap = Secrets.Redact(snap); // ce que la commande a affiché (dernières lignes, progression)
        jt.Last = snap;
        return snap;
    }

    /// <summary>Le shell lanceur de Claude exécute lui-même la commande (ex. une cmdlet PowerShell).</summary>
    JobSnapshot? ClaudeBuiltin(Native.ProcEntry he, ProcHandle hp, long ts)
    {
        var started = DateTime.FromFileTimeUtc(hp.Creation).ToLocalTime();
        if ((DateTime.Now - started).TotalSeconds < 3) return null; // les commandes éclair ne nous intéressent pas
        hp.Sample(_tick, ts);
        string key = $"claude:{he.Pid}:{hp.Creation}";
        if (!_jobs.TryGetValue(key, out var jt))
            _jobs[key] = jt = new JobTrack
            {
                Key = key,
                ExitHandle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, he.Pid),
            };
        jt.SmoothIo = jt.Last == null ? hp.IoRate : jt.SmoothIo * 0.5 + hp.IoRate * 0.5;
        var tail = ClaudeTail(jt, hp.Creation); // lanceur PowerShell : lancé pour cette commande-là
        string shell = Shells.Pretty(he.Name);
        var ev = _hookInbox.Match($"{he.Pid}:{hp.Creation}", hp.Creation);
        var snap = new JobSnapshot
        {
            Key = key,
            Pid = he.Pid,
            Title = ev != null ? Clip(ev.Description ?? FirstLine(ev.Command)) : L.T($"Commande {shell} de Claude", $"Claude {shell} command"),
            HistoryKey = ev != null ? DurationHistory.KeyFor(FirstLine(ev.Command)) : null,
            LabelCommand = ev?.Command,
            HasDescription = ev?.Description != null,
            ShellExe = ev != null ? he.Name : null,
            Cwd = ev?.Cwd,
            CommandLine = ev?.Command ?? L.T("(commande lancée par Claude, texte non visible de l'extérieur)", "(command run by Claude, text not visible from outside)"),
            ExeName = he.Name,
            ShellName = ev?.Project is string proj ? "Claude · " + proj : "Claude",
            FromClaude = true,
            OutputFile = jt.OutputFile,
            StartedAt = started,
            CpuPercent = hp.CpuPct,
            MemoryBytes = hp.Mem,
            IoBytesPerSec = jt.SmoothIo,
            ProcessCount = 1,
            IsBuiltin = true,
        };
        return Finish(jt, snap, tail);
    }

    /// <summary>Commande interne au shell (Invoke-WebRequest, Copy-Item…) : pas de processus enfant à voir.</summary>
    JobSnapshot? CheckBuiltin(Native.ProcEntry he, ProcHandle hp, long ts)
    {
        hp.Sample(_tick, ts);
        if (!_hosts.TryGetValue(he.Pid, out var hs) || hs.Creation != hp.Creation)
            _hosts[he.Pid] = hs = new HostState { Creation = hp.Creation };
        hs.SeenTick = _tick;

        bool active = hp.CpuPct > 3 || hp.IoRate > 64 * 1024;
        hs.ActiveStreak = active ? hs.ActiveStreak + 1 : 0;
        if (!hs.Busy && hs.ActiveStreak < 2) return null;

        var tail = ConsoleReader.Read(he.Pid);
        if (tail == null || ProgressParser.IsPrompt(tail.CursorLine)) { hs.Busy = false; return null; }

        string text = string.Join('\n', tail.Lines);
        if (!hs.Busy)
        {
            hs.Busy = true;
            hs.Since = DateTime.Now.AddSeconds(-2);
            hs.QuietTicks = 0;
            hs.Key = $"sh:{he.Pid}:{hp.Creation}:{_tick}";
            hs.Title = ProgressParser.LastTypedCommand(tail);
        }
        else
        {
            hs.QuietTicks = !active && text == hs.LastText ? hs.QuietTicks + 1 : 0;
            if (hs.QuietTicks >= 5) { hs.Busy = false; return null; }
        }
        hs.LastText = text;

        if (!_jobs.TryGetValue(hs.Key!, out var jt))
            _jobs[hs.Key!] = jt = new JobTrack { Key = hs.Key! };
        jt.SmoothIo = jt.Last == null ? hp.IoRate : jt.SmoothIo * 0.5 + hp.IoRate * 0.5;

        string title = hs.Title ?? L.T($"Commande {Shells.Pretty(he.Name)}", $"{Shells.Pretty(he.Name)} command");
        var snap = new JobSnapshot
        {
            Key = hs.Key!,
            Pid = he.Pid,
            Title = title.Length > 90 ? title[..89] + "…" : title,
            HistoryKey = DurationHistory.KeyFor(hs.Title),
            LabelCommand = hs.Title,
            ShellExe = hs.Title != null ? he.Name : null,
            Cwd = jt.CwdRead ? jt.Cwd : (jt.CwdRead = true, jt.Cwd = Native.GetCurrentDirectory(he.Pid)).Item2,
            CommandLine = hs.Title ?? L.T("(commande interne du shell)", "(built-in shell command)"),
            ExeName = he.Name,
            ShellName = Shells.Pretty(he.Name),
            StartedAt = hs.Since,
            CpuPercent = hp.CpuPct,
            MemoryBytes = hp.Mem,
            IoBytesPerSec = jt.SmoothIo,
            ProcessCount = 1,
            IsBuiltin = true,
        };
        return Finish(jt, snap, tail);
    }
}
