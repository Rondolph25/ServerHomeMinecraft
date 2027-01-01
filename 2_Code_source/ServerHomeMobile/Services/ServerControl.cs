namespace ServerHomeMobile.Services;

// Même gestion tmux que RemoteServerSession du logiciel Windows : une session nommée par dossier de serveur.
public sealed class ServerControl
{
    private readonly Remote remote;
    private readonly string directory;
    private readonly string session;

    public string Directory => directory;

    public ServerControl(Remote remote, string directory)
    {
        this.remote = remote;
        this.directory = directory;
        session = "serverhome_" + Sh.Sha256Hex(directory);
    }

    private static string Q(string v) => Sh.Q(v);
    private string Target => Q("=" + session + ":0.0");
    private string Prefix => "command -v tmux >/dev/null 2>&1 || { echo 'tmux est requis (sudo apt install tmux).' >&2; exit 1; }; "
        + "dir=$(readlink -f -- " + Q(directory) + ") || exit 1; test -d \"$dir\" || { echo 'Dossier du serveur introuvable.' >&2; exit 1; }; ";
    private string Lock => "command -v flock >/dev/null 2>&1 || { echo 'flock est requis.' >&2; exit 1; }; "
        + "exec 9>\"$dir/.serverhome-control.lock\" || exit 1; flock -w 10 9 || { echo 'Une autre opération est en cours sur ce serveur.' >&2; exit 1; }; ";
    private string HasSession => "tmux has-session -t " + Q("=" + session) + " 2>/dev/null";
    private string DetectExternal => "pids=$(pgrep -x java); code=$?; "
        + "if [ \"$code\" -ne 0 ] && [ \"$code\" -ne 1 ]; then echo 'Impossible de lister les processus Java.' >&2; exit 1; fi; "
        + "for pid in $pids; do cwd=$(readlink -f -- /proc/$pid/cwd 2>/dev/null) || { [ ! -d /proc/$pid ] && continue; echo 'Impossible d inspecter un processus Java.' >&2; exit 1; }; "
        + "if [ \"$cwd\" = \"$dir\" ]; then echo EXTERNAL; exit 0; fi; done; ";

    public ServerState Status()
    {
        string result = remote.Run("if ! command -v tmux >/dev/null 2>&1; then echo MISSING_TMUX; exit 0; fi; "
            + Prefix + "if " + HasSession + "; then echo MANAGED; exit 0; fi; " + DetectExternal + "echo STOPPED", TimeSpan.FromSeconds(20)).Trim();
        return result switch
        {
            "MANAGED" => ServerState.Running,
            "EXTERNAL" => ServerState.External,
            "STOPPED" => ServerState.Stopped,
            "MISSING_TMUX" => ServerState.MissingTmux,
            _ => throw new RemoteException("État du serveur inattendu : " + result)
        };
    }

    public bool HasLauncher() => remote.Run("test -f " + Q(directory + "/start.sh") + " -o -f " + Q(directory + "/run.sh") + " && echo YES || echo NO").Trim() == "YES";

    public void Start()
    {
        string script = Prefix + Lock + "if " + HasSession + "; then echo MANAGED; exit 0; fi; " + DetectExternal
            + "if [ -f \"$dir/start.sh\" ]; then script=./start.sh; elif [ -f \"$dir/run.sh\" ]; then script=./run.sh; else echo 'Ni start.sh ni run.sh trouvé.' >&2; exit 1; fi; "
            + "launch=\"bash $script\"; if [ -s \"$dir/.serverhome-cpus\" ] && command -v taskset >/dev/null 2>&1; then cpus=$(head -n 1 \"$dir/.serverhome-cpus\" | tr -d ' \\r'); case \"$cpus\" in ''|*[!0-9,-]*) ;; *) taskset -c \"$cpus\" true 2>/dev/null && launch=\"taskset -c $cpus bash $script\";; esac; fi; "
            + "tmux new-session -d -s " + Q(session) + " -c \"$dir\" \"$launch\" 9>&- || exit 1; echo STARTED";
        string result = remote.Run(script, TimeSpan.FromSeconds(30)).Trim();
        if (result != "STARTED" && result != "MANAGED" && result != "EXTERNAL") throw new RemoteException("Réponse inattendue au démarrage : " + result);
    }

    public string Send(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Any(char.IsControl)) throw new ArgumentException("Saisissez une seule commande sans caractère de contrôle.");
        string result = remote.Run("if ! command -v tmux >/dev/null 2>&1; then echo MISSING_TMUX; exit 0; fi; " + Prefix + Lock
            + "if ! " + HasSession + "; then echo NO_SESSION; exit 0; fi; "
            + "tmux send-keys -t " + Target + " -l -- " + Q(input) + " && tmux send-keys -t " + Target + " Enter && echo SENT", TimeSpan.FromSeconds(20)).Trim();
        if (result == "NO_SESSION") throw new RemoteException("Le serveur n'est pas lancé par ServerHome (aucune console disponible).");
        if (result == "MISSING_TMUX") throw new RemoteException("tmux n'est pas installé sur le serveur.");
        if (result != "SENT") throw new RemoteException("Réponse inattendue : " + result);
        return result;
    }

    // Retourne null si la session a disparu.
    public string? Capture()
    {
        string result = remote.Run(Prefix
            + "if ! " + HasSession + "; then printf 'SESSION_GONE\\n'; exit 0; fi; "
            + "output=$(tmux capture-pane -p -t " + Target + " -S -500) || { printf 'SESSION_GONE\\n'; exit 0; }; "
            + "printf 'CAPTURED\\n%s' \"$output\"", TimeSpan.FromSeconds(20));
        if (result == "SESSION_GONE\n") return null;
        const string prefix = "CAPTURED\n";
        if (!result.StartsWith(prefix, StringComparison.Ordinal)) throw new RemoteException("Capture de console inattendue.");
        return result.Substring(prefix.Length);
    }

    public void ForceStop()
    {
        string result = remote.Run("if ! command -v tmux >/dev/null 2>&1; then echo MISSING_TMUX; exit 0; fi; " + Prefix + Lock
            + "if ! " + HasSession + "; then echo NO_SESSION; exit 0; fi; "
            + "tty=$(tmux display-message -p -t " + Target + " '#{pane_tty}') || exit 1; case \"$tty\" in /dev/pts/[0-9]*) ;; *) echo 'Terminal inattendu : arrêt forcé refusé.' >&2; exit 1;; esac; "
            + "pkill -KILL -u \"$(id -u)\" -t \"${tty#/dev/}\" -x java; code=$?; [ \"$code\" -eq 0 ] || [ \"$code\" -eq 1 ] || { echo 'Impossible d arrêter Java.' >&2; exit 1; }; "
            + "if " + HasSession + "; then tmux kill-session -t " + Q("=" + session) + " || exit 1; fi; echo SENT", TimeSpan.FromSeconds(30)).Trim();
        if (result != "SENT" && result != "NO_SESSION") throw new RemoteException("Arrêt forcé non confirmé : " + result);
    }

    public void InstallTmux() => remote.RunSudo("export DEBIAN_FRONTEND=noninteractive; apt-get update -qq && apt-get install -y -qq tmux");

    public async Task<bool> WaitForStopAsync(TimeSpan timeout)
    {
        DateTime end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            ServerState state = await Task.Run(Status);
            if (state == ServerState.Stopped) return true;
            await Task.Delay(1500);
        }
        return false;
    }
}

public enum ServerState { Stopped, Running, External, MissingTmux }
