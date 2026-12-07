# aidd-script

aidd のツール（ai-harness-main / aidd-create-docs / aidd-template / aidd-docs）をインストール・更新するための
セットアップスクリプトと、`aidd` CLI 本体（.NET）を持つリポジトリ。

## 構成

| パス | 役割 |
| -- | -- |
| `setup.sh`（Linux / WSL）/ `setup_macos.sh`（macOS）/ `setup.ps1`（Windows） | 初回ブートストラップ用スクリプト。curl/`Invoke-WebRequest` でダウンロードしてから実行する delivery を想定する |
| `src/main/` | `aidd` CLI 本体（`aidd.csproj`）のソース |

## setup.sh / setup_macos.sh / setup.ps1 が行うこと

1. git / .NET SDK 10 の確認・導入（Linux は各ディストリのパッケージマネージャ、macOS は Homebrew〔無ければ Homebrew 自体も導入〕、Windows は winget）。Linux は .NET の実行に必要な libicu も確認・導入する
2. `aidd-script` 自身を `~/.aidd/aidd-script` へ clone し、そこから `aidd` CLI を `~/.aidd/aidd-script/publish` へ発行
3. `aidd --update-aidd` で `~/.aidd` のツール一式（ai-harness-main / aidd-create-docs / aidd-template / aidd-docs / aidd-script）を clone・発行
4. 各ツールの `publish/` を PATH へ追加し、`aidd --version` / `ai-harness-main --doctor` / `aidd-create-docs --version` で動作確認

プロジェクトには触れない（プロジェクトの配線・初期化は行わない）。

再実行しても安全（各手順は導入済みなら読み飛ばす。ただし `aidd --update-aidd` が管理するツール一式は
仕様上、毎回最新へ差し替わる）。

### 使い方

```bash
# ダウンロードしてから実行する（curl | bash は使わない。詳細は setup.sh 冒頭のコメントを参照）
curl -fsSL -o /tmp/aidd-setup.sh https://raw.githubusercontent.com/amagrammers/aidd-script/main/setup.sh
bash /tmp/aidd-setup.sh                  # 無料版（community）
bash /tmp/aidd-setup.sh --edition dev    # 版を指定する場合
```

```bash
# macOS
curl -fsSL -o /tmp/aidd-setup-macos.sh https://raw.githubusercontent.com/amagrammers/aidd-script/main/setup_macos.sh
bash /tmp/aidd-setup-macos.sh                  # 無料版（community）
bash /tmp/aidd-setup-macos.sh --edition dev    # 版を指定する場合
```

macOS 版は PATH を `~/.zshrc`（`$SHELL` が bash のときは `~/.bash_profile`）へ書く。Apple Silicon（`osx-arm64`）と
Intel（`osx-x64`）の両方に対応し、macOS 以外で実行するとエラーで止まる。

```powershell
irm https://raw.githubusercontent.com/amagrammers/aidd-script/main/setup.ps1 -OutFile aidd-setup.ps1
.\aidd-setup.ps1                  # 無料版（community）
.\aidd-setup.ps1 --edition dev    # 版を指定する場合
```

実行するディレクトリは問わない。

共通オプション（`setup.sh` / `setup_macos.sh` / `setup.ps1` とも。書式は `--org <値>` で統一）:

| オプション | 既定値 | 内容 |
| -- | -- | -- |
| `--edition` | `community` | 取得する版（下の「edition」を参照）。指定した値は `~/.aidd/config.json` に保存される |
| `--protocol` | `https` | リポジトリ取得プロトコル（`https` / `ssh`） |
| `--ssh-name` | `github.com` | ssh の URL `git@<ssh-name>:<org>/<repo>.git` のホスト部分。`~/.ssh/config` の `Host` エイリアス名を指定する（アカウントごとに鍵を使い分ける用途）。`--protocol ssh` のときだけ指定できる（https で指定するとエラー） |
| `--org` | `amagrammers` | 取得元の GitHub org（aidd-script 自身は public のため、この指定に依らず `https://github.com/amagrammers/aidd-script.git` 固定） |
| `--branch` | `main` | 取得元ブランチ |

`--protocol` / `--ssh-name` / `--branch` は、環境変数 `AIDD_PROTOCOL` / `AIDD_SSH_NAME` / `AIDD_BRANCH` でも
指定できる（引数が環境変数より優先。空の環境変数は未指定扱い）。`aidd --update-aidd` も同じ。

例: `.\aidd-setup.ps1 --org rgp-lab --edition dev`

### edition

| edition | 対象 | 取得元 |
| -- | -- | -- |
| `community` | 無料版 | `<org>/<repo>-community` |
| `pro` | | なし（指定するとエラー） |
| `enterprise` | | なし（指定するとエラー） |
| `dev` | 開発者向け | `<org>/<repo>` |

`<repo>` は `ai-harness-main` / `aidd-create-docs` / `aidd-template` / `aidd-docs`。`aidd-script` は全 edition 共通。
`~/.aidd` のディレクトリ名は edition に依らず `<repo>`。

edition は 引数 `--edition` > `~/.aidd/config.json` の保存値 > `community` の順で決まる。保存値が無く、
ツールが `~/.aidd` に導入済みの場合は `--edition` の指定が必要。保存は `--update-aidd` が成功したときに行う。

## aidd CLI（`src/main/`）

```
aidd --version
aidd --update-aidd [--edition community|pro|enterprise|dev] [--protocol https|ssh] [--ssh-name <name>] [--org <org>] [--branch <branch>]
aidd --build
aidd --init
aidd --update-project
```

- **`aidd --version`** — `aidd <バージョン>+<コミット>` を標準出力へ出す（バージョンは `aidd.csproj` の `<Version>`）。引数は取らない。setup の動作確認が使う

`--update-aidd` と `--build` は `~/.aidd`（マシン側）、`--init` と `--update-project` はカレントディレクトリ（プロジェクト側）が対象。

`aidd/spec/design/`・`aidd/spec/management/` は aidd-docs の仕様書の写しであり、配布物としてツールが置換する。
`core/` は必須。`management/` は aidd-docs に在る場合だけ配る（`community` の aidd-docs には無い）。
プロジェクトの設計の正本（`aidd/design/`）・運営データ（`aidd/management/`）は別のディレクトリで、
`aidd --init` / `--update-project` は `aidd/spec/` の外を削除・変更しない。

- **`aidd --init`** — 引数なし。取得はせず、`~/.aidd/aidd-template` の中身と、`~/.aidd/aidd-docs` の
  `core/`（`aidd/spec/design/` として配置）・`management/`（`aidd/spec/management/` として配置）を、
  フォルダごとカレントディレクトリへコピーする。`aidd-template` 側の `.git/` と `aidd/spec/` は
  コピーしない。ルートの `README.md` も対象外（プロジェクト側の README を巻き込まない）。`~/.aidd` に無ければ
  `aidd --update-aidd` を先に実行するよう促して中断する。上書きはしない。書き込み前に衝突を全件検査し、
  既存のファイル・ディレクトリと衝突する、またはコピー元同士で出力先が重なるものが 1 つでもあれば
  何も変更せず中断する
- **`aidd --update-aidd`** — `~/.aidd/<repo>` に ai-harness-main・aidd-create-docs・aidd-script・aidd-template・
  aidd-docs の clone を置き、指定した edition/org/branch と比べて**差分があるときだけ**更新する（`git fetch` →
  HEAD と比較 → 差分があれば `reset --hard` で揃える。ローカル変更は破棄される）。差分が無ければ何もしない。
  変更前に全取得元の指定ブランチを確認し、1 つでも取得できなければ何も変更せず中断する。
  ai-harness-main・aidd-create-docs・aidd-script（aidd 自身）は更新があったとき、発行物が無いとき、
  または edition を切り替えたとき（aidd 自身を除く）に
  clone 内からビルドし、self-contained 単一ファイルとして `<repo>/publish/` へ再発行する。
  aidd 自身の再発行は最後に行い、実行中のプロセスは旧版のまま終了する（次回から新版）。実行中の exe は
  上書きできないため、既存の exe を `.old` へ改名してから発行する。aidd-template・aidd-docs はビルドしない。
  clone を持たない旧配置があれば削除して clone し直す
- **`aidd --build`** — 引数なし。取得はせず、`~/.aidd` の ai-harness-main・aidd-create-docs・aidd-script を
  今の作業ツリーのままビルドし、差分の有無に依らず `<repo>/publish/` へ再発行する。ai-harness-main の daemon は
  発行前に停止し、発行後に再起動する。aidd 自身の再発行は最後に行う。ソースが 1 つでも無ければ何もせず中断する。
  aidd-template・aidd-docs はビルド対象が無い。edition の保存値は変えない
- **`aidd --update-project`** — 引数なし。取得はせず、`~/.aidd/aidd-docs` の `core/`（`aidd/spec/design/` へ）・
  `management/`（`aidd/spec/management/` へ）でカレントディレクトリの `aidd/spec/` を丸ごと置換する
  （`aidd/spec/` にしか無いファイルは消える。親の `aidd/` が無ければ作る。`aidd/spec/` の外は削除しない）。`~/.aidd` に無ければ
  `aidd --update-aidd` を先に実行するよう促して中断する。途中で失敗しても既存の `aidd/spec/` は残る。
  あわせて `~/.aidd/aidd-template` の `.claude/`・`.codex/`・`.agents/` を、**テンプレートに存在するファイル単位**で
  上書きコピーする（ディレクトリ単位の置換・削除はしない。プロジェクト側で足した skills / agents / rules
  などテンプレートに無いファイルは触らない）。`.claude/settings.json` と `.codex/hooks.json` は利用者が
  手を入れるため、既存なら上書きしない（無ければ作る）。`.claude/settings.local.json` と
  `.claude/harness/logs/` は対象外。テンプレート側で削除・改名したファイルはプロジェクト側に残る

### `~/.aidd` の構成

```
~/.aidd/
  config.json         選択中の edition
  aidd-script/        clone（setup が初回に配置。以降は `--update-aidd` が更新・再発行する）
    publish/          aidd 実行体（PATH）
  ai-harness-main/    clone
    publish/          ai-harness-main 実行体と lib/（PATH）
  aidd-create-docs/   clone
    publish/          aidd-create-docs 実行体と lib/（PATH）
  aidd-template/      clone（`--init` が中身をコピーする）
  aidd-docs/          clone（`--init` / `--update-project` が core/ と management/ を読む）
```

## 関係

`ai-harness` ワークスペースの隣接プロダクト（`ai-harness-main` / `aidd-create-docs` / `aidd-docs` /
`aidd-template`）とは別リポジトリ・別ライフサイクル。本リポジトリはそれらを導入・更新する側であり、
コード上の参照関係は持たない（`aidd` CLI が実行時に git 経由で取得するのみ）。
