using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aidd;

internal static class Program
{
    private static readonly string InstallDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aidd");
    // ~/.aidd/<repo> は各リポジトリの clone。ビルド成果物は <repo>/publish に置く。
    private static readonly string HarnessRepoDir = Path.Combine(InstallDir, "ai-harness-main");
    private static readonly string CreateDocsRepoDir = Path.Combine(InstallDir, "aidd-create-docs");
    private static readonly string AiddRepoDir = Path.Combine(InstallDir, "aidd-script");
    private static readonly string TemplateRepoDir = Path.Combine(InstallDir, "aidd-template");
    private static readonly string DocsRepoDir = Path.Combine(InstallDir, "aidd-docs");
    private static readonly string ConfigPath = Path.Combine(InstallDir, "config.json");

    private const string DefaultEdition = "community";

    // edition ごとの取得元リポジトリ名の接尾辞。null は取得元を持たない edition。
    private static readonly Dictionary<string, string?> EditionRepoSuffixes = new()
    {
        ["community"] = "-community",
        ["pro"] = null,
        ["enterprise"] = null,
        ["dev"] = "",
    };

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            return Fail("使い方: aidd --version | " +
                         "aidd --update-aidd [--edition community|pro|enterprise|dev] [--protocol https|ssh] " +
                         "[--ssh-name <name>] [--org <org>] [--branch <branch>] | " +
                         "aidd --build | aidd --init | aidd --update-project");
        }

        try
        {
            var command = args[0];

            switch (command)
            {
                case "--version":
                    RunVersion(args.Skip(1).ToArray());
                    return 0;
                case "--update-aidd":
                    RunUpdateAidd(ParseOptions(args.Skip(1).ToArray()));
                    return 0;
                case "--build":
                    RunBuild(args.Skip(1).ToArray());
                    return 0;
                case "--init":
                    RunInit(args.Skip(1).ToArray());
                    return 0;
                case "--update-project":
                    RunUpdateProject(args.Skip(1).ToArray());
                    return 0;
                default:
                    return Fail($"不明な引数です: {command}");
            }
        }
        catch (AiddException ex)
        {
            return Fail(ex.Message);
        }
        catch (Exception ex)
        {
            return Fail($"予期しないエラーが発生しました: {ex.Message}");
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"[aidd] {message}");
        return 1;
    }

    private static void Log(string message) => Console.WriteLine($"[aidd] {message}");

    // ---- --update-aidd のオプション（--edition / --protocol / --ssh-name / --org / --branch） ----

    private static Dictionary<string, string> ParseOptions(IReadOnlyList<string> args)
    {
        var result = new Dictionary<string, string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new AiddException($"不明な引数です: {arg}");
            }
            var name = arg[2..];
            if (i + 1 >= args.Count)
            {
                throw new AiddException($"--{name} には値が必要です。");
            }
            result[name] = args[++i];
        }
        return result;
    }

    private static void ValidateOptions(IReadOnlyDictionary<string, string> options, params string[] allowedKeys)
    {
        var allowed = new HashSet<string>(allowedKeys);
        foreach (var key in options.Keys)
        {
            if (!allowed.Contains(key))
            {
                throw new AiddException($"不明な引数です: --{key}");
            }
        }
    }

    private static string GetOption(IReadOnlyDictionary<string, string> options, string name, string defaultValue)
        => options.TryGetValue(name, out var value) ? value : defaultValue;

    // 引数 > 環境変数 の順で解決する。空の環境変数は未指定として扱う。
    private static string? GetOptionOrEnv(IReadOnlyDictionary<string, string> options, string name, string envName)
    {
        if (options.TryGetValue(name, out var value)) return value;
        var env = Environment.GetEnvironmentVariable(envName);
        return string.IsNullOrEmpty(env) ? null : env;
    }

    // ---- edition（~/.aidd/config.json に保存する） ----

    private static string? LoadSavedEdition()
    {
        if (!File.Exists(ConfigPath)) return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(ConfigPath)) is JsonObject config
                && config["edition"] is JsonValue value
                && value.TryGetValue<string>(out var edition))
            {
                return edition;
            }
        }
        catch (JsonException)
        {
            // 下の例外で報告する
        }
        throw new AiddException($"{ConfigPath} を読めません。--edition を指定して書き直すには、このファイルを削除してください。");
    }

    private static void SaveEdition(string edition)
    {
        var config = new JsonObject { ["edition"] = edition };
        File.WriteAllText(ConfigPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    // 引数 > 保存値 > 既定値。保存値が無いのにツールが導入済みの場合は、既定値で取得元を
    // 差し替えないよう、指定を要求する。
    private static string ResolveEdition(string? requested, string? saved)
    {
        var edition = requested ?? saved;
        if (edition is null)
        {
            string[] toolDirs = [HarnessRepoDir, CreateDocsRepoDir, TemplateRepoDir, DocsRepoDir];
            if (toolDirs.Any(Directory.Exists))
            {
                throw new AiddException(
                    $"導入済みの環境ですが edition が保存されていません。aidd --update-aidd --edition <{EditionNames()}> で指定してください。");
            }
            edition = DefaultEdition;
        }
        if (!EditionRepoSuffixes.ContainsKey(edition))
        {
            throw new AiddException($"--edition は {EditionNames()} のいずれかです: {edition}");
        }
        return edition;
    }

    private static string EditionNames() => string.Join('|', EditionRepoSuffixes.Keys);

    // sshName は ssh のときだけ意味を持つ（~/.ssh/config の Host エイリアス名。git@<sshName>:... の
    // ホスト部分）。未指定は github.com。https で指定されたら黙って無視せずエラーにする。
    private static string BuildRepoUrl(string protocol, string? sshName, string org, string repoName)
    {
        if (protocol != "ssh" && sshName is not null)
        {
            throw new AiddException("--ssh-name（AIDD_SSH_NAME）は --protocol ssh のときだけ指定できます。");
        }
        return protocol switch
        {
            "https" => $"https://github.com/{org}/{repoName}.git",
            "ssh" => $"git@{sshName ?? "github.com"}:{org}/{repoName}.git",
            _ => throw new AiddException($"--protocol は https か ssh のいずれかです: {protocol}"),
        };
    }

    // ---- --version（バージョンを標準出力へ。setup の動作確認が使う） ----

    private static void RunVersion(IReadOnlyList<string> args)
    {
        if (args.Count > 0)
        {
            throw new AiddException($"--version は引数を取りません: {args[0]}");
        }

        // csproj の <Version>。SDK が付ける「+<コミット>」も含めて表示する
        var version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? throw new AiddException("バージョン情報を取得できません。");
        Console.WriteLine($"aidd {version}");
    }

    // ---- --update-aidd（~/.aidd のツール一式: ai-harness-main / aidd-create-docs / aidd-docs） ----

    private static void RunUpdateAidd(IReadOnlyDictionary<string, string> options)
    {
        ValidateOptions(options, "edition", "protocol", "ssh-name", "org", "branch");
        var protocol = GetOptionOrEnv(options, "protocol", "AIDD_PROTOCOL") ?? "https";
        var sshName = GetOptionOrEnv(options, "ssh-name", "AIDD_SSH_NAME");
        var org = GetOption(options, "org", "amagrammers");
        var branch = GetOptionOrEnv(options, "branch", "AIDD_BRANCH") ?? "main";

        var savedEdition = LoadSavedEdition();
        var edition = ResolveEdition(options.GetValueOrDefault("edition"), savedEdition);
        var suffix = EditionRepoSuffixes[edition]
            ?? throw new AiddException($"edition「{edition}」には取得元がありません。何も変更していません。");
        string RepoUrl(string name) => BuildRepoUrl(protocol, sshName, org, name + suffix);

        var harnessUrl = RepoUrl("ai-harness-main");
        var createDocsUrl = RepoUrl("aidd-create-docs");
        var templateUrl = RepoUrl("aidd-template");
        var docsUrl = RepoUrl("aidd-docs");
        // aidd-script は public で全 edition 共通のため、固定の https URL から取得する
        const string aiddUrl = "https://github.com/amagrammers/aidd-script.git";

        Directory.CreateDirectory(InstallDir);
        RequireCommand("git");
        RequireCommand("dotnet");
        // 一部だけ差し替わった状態を避けるため、何かを変更する前に全取得元を確かめる
        RequireRemoteBranches([harnessUrl, createDocsUrl, aiddUrl, templateUrl, docsUrl], branch);
        Log($"edition: {edition}（branch: {branch}）");

        // 旧配置の削除は発行済み exe を消すため、daemon を先に止める（Windows のファイルロック対策）
        if (IsLegacyLayout(HarnessRepoDir)) StopAiHarnessMain();

        var harnessChanged = SyncRepo(harnessUrl, branch, HarnessRepoDir, "ai-harness-main");
        var createDocsChanged = SyncRepo(createDocsUrl, branch, CreateDocsRepoDir, "aidd-create-docs");
        var aiddChanged = SyncRepo(aiddUrl, branch, AiddRepoDir, "aidd-script");
        SyncRepo(templateUrl, branch, TemplateRepoDir, "aidd-template");
        SyncRepo(docsUrl, branch, DocsRepoDir, "aidd-docs");

        // 差分が無くても、発行物が無い（前回の失敗など）か edition を切り替えるときはビルドする
        var editionChanged = edition != savedEdition;
        var harnessNeedsPublish = harnessChanged || editionChanged || !File.Exists(ExePath(HarnessRepoDir, "ai-harness-main"));
        var createDocsNeedsPublish = createDocsChanged || editionChanged || !File.Exists(ExePath(CreateDocsRepoDir, "aidd-create-docs"));

        if (harnessNeedsPublish)
        {
            StopAiHarnessMain();
            PublishHarness();
        }
        if (createDocsNeedsPublish) PublishCreateDocs();
        if (harnessNeedsPublish) RestartAiHarnessMain();

        // aidd 自身は最後に更新する（実行中のこのプロセスは旧版のまま終了し、次回から新版になる）
        if (aiddChanged || !File.Exists(ExePath(AiddRepoDir, "aidd"))) PublishAidd();

        // 途中で失敗した切り替えを次回も「切り替え」と扱えるよう、全て成功してから保存する
        SaveEdition(edition);
        Log("アップデート完了。");
    }

    // ---- --build（~/.aidd の clone を、今の作業ツリーのままビルドして再発行する。取得はしない） ----

    private static void RunBuild(IReadOnlyList<string> args)
    {
        if (args.Count > 0)
        {
            throw new AiddException($"--build は引数を取りません: {args[0]}");
        }
        RequireCommand("dotnet");

        // 一部だけ再発行して中断しないよう、先に全プロジェクトの有無を確かめる
        string[] projects =
        [
            ProjectPath(HarnessRepoDir, HarnessCsproj),
            ProjectPath(CreateDocsRepoDir, CreateDocsCsproj),
            ProjectPath(AiddRepoDir, AiddCsproj),
        ];
        var missing = projects.Where(p => !File.Exists(p)).ToList();
        if (missing.Count > 0)
        {
            throw new AiddException(
                $"{string.Join("、", missing)} がありません。先に aidd --update-aidd を実行してください。");
        }

        StopAiHarnessMain();
        PublishHarness();
        PublishCreateDocs();
        RestartAiHarnessMain();
        // aidd 自身は最後に再発行する（実行中のこのプロセスは旧版のまま終了し、次回から新版になる）
        PublishAidd();

        Log("ビルド完了。");
    }

    // ---- 発行 ----

    private const string HarnessCsproj = "src/main/ai-harness-main.csproj";
    private const string CreateDocsCsproj = "src/main/aidd-create-docs.csproj";
    private const string AiddCsproj = "src/main/aidd.csproj";

    private static string ProjectPath(string repoDir, string csprojRelative)
        => Path.Combine(repoDir, csprojRelative.Replace('/', Path.DirectorySeparatorChar));

    private static void PublishHarness() => PublishDotnetTool(
        HarnessRepoDir, "ai-harness-main",
        csprojRelative: HarnessCsproj,
        pluginDirPrefix: "ai-harness-",
        baselibFileName: "ai-harness-baselib.dll",
        selfExtract: true);

    private static void PublishCreateDocs() => PublishDotnetTool(
        CreateDocsRepoDir, "aidd-create-docs",
        csprojRelative: CreateDocsCsproj,
        pluginDirPrefix: "aidd-section-",
        baselibFileName: "aidd-create-docs-baselib.dll",
        selfExtract: false);

    private static void PublishAidd() => PublishDotnetTool(
        AiddRepoDir, "aidd",
        csprojRelative: AiddCsproj,
        pluginDirPrefix: null,
        baselibFileName: null,
        selfExtract: false);

    private static void RequireCommand(string name)
    {
        if (!CommandExists(name))
        {
            throw new AiddException($"{name} が見つかりません。先に setup を実行してください。");
        }
    }

    private static string CurrentRid()
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        return $"linux-{arch}";
    }

    private static string PublishDir(string repoDir) => Path.Combine(repoDir, "publish");

    private static string ExePath(string repoDir, string exeName)
        => Path.Combine(PublishDir(repoDir), OperatingSystem.IsWindows() ? exeName + ".exe" : exeName);

    // repoDir（~/.aidd/<repo> の clone）からビルドし、成果物を repoDir/publish へ発行する。
    private static void PublishDotnetTool(
        string repoDir, string exeName,
        string csprojRelative, string? pluginDirPrefix, string? baselibFileName, bool selfExtract)
    {
        var installDir = PublishDir(repoDir);
        Log($"{exeName} を {installDir} へ再発行します…");

        // 実行中の exe は Windows では上書き・削除できないが、名前の変更はできる。aidd 自身を
        // 再発行する場合に備え、先に退避する（.old は次回の再発行で削除される）。
        var currentExe = ExePath(repoDir, exeName);
        if (File.Exists(currentExe))
        {
            File.Move(currentExe, currentExe + ".old", overwrite: true);
        }
        // 失敗した発行の残骸を「発行済み」と取り違えないよう、先に消す
        TryDelete(installDir);
        Directory.CreateDirectory(installDir);

        Log("本体を発行します（self-contained 単一ファイル）…");
        var csproj = ProjectPath(repoDir, csprojRelative);
        var publishArgs = new List<string>
        {
            "publish", csproj,
            "-c", "Release",
            "-r", CurrentRid(),
            "--self-contained", "true",
            "-p:PublishSingleFile=true",
        };
        if (selfExtract)
        {
            publishArgs.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
        }
        // -tl:off は dotnet の要約表示（ターミナルロガー）を切る。端末へ直に出すと、日本語環境で
        // 語順の崩れた要約になるため。
        publishArgs.AddRange(["-tl:off", "-o", installDir]);
        Run("dotnet", [.. publishArgs]);

        // プラグインを持つツール（ai-harness-main / aidd-create-docs）だけ lib/ を作る
        if (pluginDirPrefix is not null && baselibFileName is not null)
        {
            var libDir = Path.Combine(installDir, "lib");
            Directory.CreateDirectory(libDir);

            var pluginsRoot = Path.Combine(repoDir, "src", "plugins");
            if (Directory.Exists(pluginsRoot))
            {
                foreach (var dir in Directory.GetDirectories(pluginsRoot, pluginDirPrefix + "*"))
                {
                    var csprojFile = Directory.GetFiles(dir, "*.csproj").FirstOrDefault();
                    if (csprojFile is null) continue;
                    Log($"  同梱プラグインをビルドします: {Path.GetFileName(dir)}");
                    Run("dotnet", "build", csprojFile, "-c", "Release", "-tl:off", "-o", libDir);
                }
            }

            // baselib は host / 本体が共有ロードするため lib/ には置かない
            var baselibPath = Path.Combine(libDir, baselibFileName);
            if (File.Exists(baselibPath)) File.Delete(baselibPath);
        }

        var exePath = ExePath(repoDir, exeName);
        if (!File.Exists(exePath))
        {
            throw new AiddException($"{exeName} の発行に失敗しました（{exePath} が見つかりません）。");
        }
        Log($"{exeName} を発行しました: {exePath}");
    }

    private static void StopAiHarnessMain()
    {
        // PATH 解決ではなく、このコマンド自身が発行した実体だけを対象にする
        // （PATH が別の配置を指している可能性を排除するため）。
        var exe = ResolveHarnessExe();
        if (exe is null)
        {
            Log("ai-harness-main が見つからないため --stop を飛ばします。");
            return;
        }
        Log("ai-harness-main --stop で常駐 daemon を停止します（再発行時のファイルロックを避けるため）…");
        _ = TryExecute(exe, ["--stop"], out _);
    }

    private static void RestartAiHarnessMain()
    {
        var exe = ResolveHarnessExe();
        if (exe is null)
        {
            Log("ai-harness-main が見つからないため --restart を飛ばします。");
            return;
        }
        Log("ai-harness-main --restart で DLL の差し替えを反映します…");
        Run(exe, "--restart");
    }

    private static string? ResolveHarnessExe()
    {
        var exeName = OperatingSystem.IsWindows() ? "ai-harness-main.exe" : "ai-harness-main";
        // 旧配置（clone なしで ~/.aidd/ai-harness-main 直下に発行していた）も停止対象に含める
        string[] candidates = [Path.Combine(PublishDir(HarnessRepoDir), exeName), Path.Combine(HarnessRepoDir, exeName)];
        return candidates.FirstOrDefault(File.Exists);
    }

    // aidd-docs のうち aidd/spec/ へ配るディレクトリ（コピー元 → aidd/spec/ 配下のコピー先）。
    // フォルダごと配る。management/ は edition によって有無が異なるため、在る場合だけ配る。aidd-docs の core/ は設計の層仕様の写しなので aidd/spec/design/ へ置く
    // （プロジェクトの設計の正本 aidd/design/ とは別物）。
    private const string SpecRelativeDir = "aidd/spec";

    private static readonly (string Source, string Dest, bool Required)[] DocsDirMap =
        [("core", "design", true), ("management", "management", false)];

    // DocsDirMap のうち ~/.aidd/aidd-docs に在るコピー元を絶対パスで返す。必須のものが無ければ中断する。
    private static List<(string Source, string Dest)> ResolveDocsDirs()
    {
        var dirs = DocsDirMap.Select(m => (Source: Path.Combine(DocsRepoDir, m.Source), m.Dest, m.Required)).ToList();
        var missing = dirs.Where(d => d.Required && !Directory.Exists(d.Source)).Select(d => d.Source).ToList();
        if (missing.Count > 0)
        {
            throw new AiddException(
                $"{string.Join("、", missing)} がありません。先に aidd --update-aidd を実行してください。");
        }
        return dirs.Where(d => Directory.Exists(d.Source)).Select(d => (d.Source, d.Dest)).ToList();
    }

    private static string DocsDirNames(IEnumerable<(string Source, string Dest)> dirs)
        => string.Join("・", dirs.Select(d => Path.GetFileName(d.Source) + "/"));

    // ---- --init（~/.aidd の aidd-template と aidd-docs の core/・management/ をカレントディレクトリへコピー。取得はしない） ----

    private static void RunInit(IReadOnlyList<string> args)
    {
        if (args.Count > 0)
        {
            throw new AiddException($"--init は引数を取りません: {args[0]}");
        }

        if (!Directory.Exists(TemplateRepoDir))
        {
            throw new AiddException($"{TemplateRepoDir} がありません。先に aidd --update-aidd を実行してください。");
        }
        var docsDirs = ResolveDocsDirs();

        var dest = Directory.GetCurrentDirectory();

        // aidd/spec/ は aidd-docs が正本なので、aidd-template 側に aidd/spec/ があってもそちらは使わない
        var templateFiles = Directory.EnumerateFiles(TemplateRepoDir, "*", SearchOption.AllDirectories)
            .Where(f => !IsUnderTopLevelDir(TemplateRepoDir, f, ".git"))
            .Where(f => !IsUnderRelativeDir(TemplateRepoDir, f, SpecRelativeDir))
            .Where(f => !IsTopLevelFile(TemplateRepoDir, f, "README.md"))
            .Select(f => (Source: f, Target: Path.Combine(dest, Path.GetRelativePath(TemplateRepoDir, f))))
            .ToList();

        var docsFiles = docsDirs
            .SelectMany(d => Directory.EnumerateFiles(d.Source, "*", SearchOption.AllDirectories)
                .Select(f => (Source: f, Target: Path.Combine(dest, SpecRelativeDir, d.Dest,Path.GetRelativePath(d.Source, f)))))
            .ToList();

        var all = templateFiles.Concat(docsFiles).ToList();

        // 一部だけ書いて失敗する状態を避けるため、書き込み前に全件の衝突を検査する
        // 既存のファイル・ディレクトリは上書きしない。template と docs の出力先が重なる場合も上書きになるため衝突とみなす
        var conflicts = all.Select(x => x.Target)
            .Where(t => File.Exists(t) || Directory.Exists(t))
            .Concat(all.GroupBy(x => x.Target).Where(g => g.Count() > 1).Select(g => g.Key))
            .Distinct()
            .ToList();
        if (conflicts.Count > 0)
        {
            var list = string.Join("\n", conflicts.Select(c => "            " + c));
            throw new AiddException($"以下のパスが既に存在する、または出力先が重複するため中断しました。何も変更していません:\n{list}");
        }

        foreach (var (src, target) in all)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(src, target, overwrite: false);
        }

        Log($"aidd-template から {templateFiles.Count} ファイル、aidd-docs（{DocsDirNames(docsDirs)}）から {docsFiles.Count} " +
            $"ファイルを {dest} へコピーしました。");
    }

    private static bool IsTopLevelFile(string root, string filePath, string fileName)
        => Path.GetRelativePath(root, filePath) == fileName;

    private static bool IsUnderRelativeDir(string root, string filePath, string relativeDir)
    {
        var rel = Path.GetRelativePath(root, filePath).Replace('\\', '/');
        return rel.StartsWith(relativeDir.Replace('\\', '/') + "/", StringComparison.Ordinal);
    }

    private static bool IsUnderTopLevelDir(string root, string filePath, string topLevelName)
    {
        var rel = Path.GetRelativePath(root, filePath);
        return rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0] == topLevelName;
    }

    // ---- --update-project（~/.aidd/aidd-docs の core/・management/ でカレントディレクトリの aidd/spec/ を置換。取得はしない） ----
    // 正本は aidd-docs の core/（aidd/spec/design/ へ）と management/（aidd/spec/management/ へ）。clone の作業ツリーをそのまま読む。
    // 削除してよいのは aidd/spec/ だけ。プロジェクトの正本 aidd/design/・aidd/management/ には触れない。

    private static void RunUpdateProject(IReadOnlyList<string> args)
    {
        if (args.Count > 0)
        {
            throw new AiddException($"--update-project は引数を取りません: {args[0]}");
        }

        var docsDirs = ResolveDocsDirs();
        if (!Directory.Exists(TemplateRepoDir))
        {
            throw new AiddException($"{TemplateRepoDir} がありません。先に aidd --update-aidd を実行してください。");
        }

        var target = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), SpecRelativeDir));
        // 再帰削除の対象は aidd/spec に厳密に限る（親の aidd/ や兄弟の aidd/design・aidd/management を巻き込まない）
        var expectedSuffix = Path.DirectorySeparatorChar + "aidd" + Path.DirectorySeparatorChar + "spec";
        if (!target.EndsWith(expectedSuffix, StringComparison.Ordinal))
        {
            throw new AiddException($"置換先が aidd/spec ではないため中断しました: {target}");
        }
        // 途中で失敗しても既存の aidd/spec/ を失わないよう、隣へ全件コピーしてから差し替える。
        var staging = target + ".new";
        TryDelete(staging);
        try
        {
            var count = 0;
            foreach (var (source, destName) in docsDirs)
            {
                foreach (var src in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var dest = Path.Combine(staging, destName, Path.GetRelativePath(source, src));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(src, dest);
                    count++;
                }
            }

            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(staging, target);
            Log($"aidd-docs（{DocsDirNames(docsDirs)}）の {count} ファイルで {target} を置換しました。");
        }
        catch
        {
            TryDelete(staging);
            throw;
        }

        UpdateToolDirs();
    }

    // aidd-template の .claude/ .codex/ .agents/ を、テンプレートに存在するファイル単位で上書きする。
    // ディレクトリ単位の置換や削除はしない（利用者・他者が足した skills / agents / rules を巻き込まないため）。
    // 利用者が手を入れる設定（settings.json / hooks.json）は既存なら上書きせず、ログ類は対象外。
    private static void UpdateToolDirs()
    {
        var dest = Directory.GetCurrentDirectory();
        string[] toolDirs = [".claude", ".codex", ".agents"];
        string[] keepIfExists = [".claude/settings.json", ".codex/hooks.json"];
        string[] excludedDirs = [".claude/harness/logs"];
        string[] excludedFiles = [".claude/settings.local.json"];

        var copied = 0;
        var kept = new List<string>();
        foreach (var dir in toolDirs)
        {
            var srcRoot = Path.Combine(TemplateRepoDir, dir);
            if (!Directory.Exists(srcRoot)) continue;

            foreach (var src in Directory.EnumerateFiles(srcRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(TemplateRepoDir, src).Replace('\\', '/');
                if (excludedFiles.Contains(rel)) continue;
                if (excludedDirs.Any(d => rel.StartsWith(d + "/", StringComparison.Ordinal))) continue;

                var target = Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar));
                if (keepIfExists.Contains(rel) && File.Exists(target))
                {
                    kept.Add(rel);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(src, target, overwrite: true);
                copied++;
            }
        }

        Log($"aidd-template の .claude/ .codex/ .agents/ から {copied} ファイルを {dest} へ上書きコピーしました（テンプレートに無いファイルは触りません）。");
        foreach (var rel in kept)
        {
            Log($"  既存のため上書きしませんでした: {rel}");
        }
    }

    // ---- リポジトリの取得（~/.aidd/<repo> に clone を置き、差分があるときだけ揃える） ----

    // .git を持たない配置（clone を置かず成果物だけを置いていた旧配置）
    private static bool IsLegacyLayout(string repoDir)
        => Directory.Exists(repoDir) && !Directory.Exists(Path.Combine(repoDir, ".git"));

    // 戻り値は「clone した、または差分を取り込んだ」か。差分が無ければ false（何も変更しない）。
    private static bool SyncRepo(string repoUrl, string branch, string repoDir, string label)
    {
        if (IsLegacyLayout(repoDir))
        {
            Log($"{label}: 旧配置（clone なし）を削除して clone し直します。");
            Directory.Delete(repoDir, recursive: true);
        }

        if (!Directory.Exists(repoDir))
        {
            Log($"{label} を {repoDir} へ clone します（branch: {branch}）…");
            Run("git", "clone", "--quiet", "--depth", "1", "--branch", branch, repoUrl, repoDir);
            return true;
        }

        // org / protocol の変更に追随するため、毎回 remote を指定どおりに揃える
        Run("git", "-C", repoDir, "remote", "set-url", "origin", repoUrl);
        Run("git", "-C", repoDir, "fetch", "--quiet", "--depth", "1", "origin", branch);
        var head = RunCapture("git", "-C", repoDir, "rev-parse", "HEAD");
        var remote = RunCapture("git", "-C", repoDir, "rev-parse", "FETCH_HEAD");
        if (head == remote)
        {
            Log($"{label}: 差分なし（{head[..7]}）。");
            return false;
        }

        Run("git", "-C", repoDir, "reset", "--quiet", "--hard", "FETCH_HEAD");
        Log($"{label}: {head[..7]} → {remote[..7]} へ更新しました。");
        return true;
    }

    private static void RequireRemoteBranches(IReadOnlyList<string> repoUrls, string branch)
    {
        var unavailable = repoUrls
            .Where(url => !TryExecute("git", ["ls-remote", "--quiet", "--exit-code", url, branch], out var exitCode, quiet: true)
                          || exitCode != 0)
            .ToList();
        if (unavailable.Count > 0)
        {
            var list = string.Join("\n", unavailable.Select(u => "            " + u));
            throw new AiddException($"以下の取得元からブランチ {branch} を取得できないため中断しました。何も変更していません:\n{list}");
        }
    }

    // ---- process helpers ----

    private static string RunCapture(string fileName, params string[] arguments)
    {
        var psi = new ProcessStartInfo(fileName) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new AiddException($"コマンドを起動できません: {fileName}");
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new AiddException($"コマンドが失敗しました: {fileName} {string.Join(' ', arguments)}");
        }
        return output;
    }

    private static void Run(string fileName, params string[] arguments)
    {
        if (!TryExecute(fileName, arguments, out var exitCode) || exitCode != 0)
        {
            throw new AiddException($"コマンドが失敗しました: {fileName} {string.Join(' ', arguments)}");
        }
    }

    private static bool CommandExists(string fileName)
    {
        return TryExecute(fileName, ["--version"], out var exitCode) && exitCode == 0;
    }

    // quiet は標準出力を捨てる（標準エラーは原因の確認に使うためそのまま出す）
    private static bool TryExecute(string fileName, IReadOnlyList<string> arguments, out int exitCode, bool quiet = false)
    {
        var psi = new ProcessStartInfo(fileName) { UseShellExecute = false, RedirectStandardOutput = quiet };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                exitCode = -1;
                return false;
            }
            if (quiet) _ = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            exitCode = process.ExitCode;
            return true;
        }
        catch (Exception)
        {
            exitCode = -1;
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // ベストエフォート
        }
    }
}

internal sealed class AiddException(string message) : Exception(message);
