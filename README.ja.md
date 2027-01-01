<p align="center">
  <a href="https://gamepadly.com/ja/desktop">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-dark.svg" />
      <source media="(prefers-color-scheme: light)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" />
      <img src="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" alt="Gamepadly / Desktop" height="40" />
    </picture>
  </a>
</p>

<p align="center">
  <strong>Nintendo Switch Pro、Switch 2 Pro、Joy-Con 2 を Windows でそのまま使える無料オープンソースツール。</strong><br />
  Bluetooth または USB-C で接続し、ゲームに合わせて出力モードを切り替えられます。<strong>Joy-Con 2 光学マウス</strong>、6軸モーション、HD振動、ペアリングガイドアニメーション、アンチチート自動解除に対応しています。
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><img src="https://img.shields.io/github/v/release/gamepadly/gamepadly-desktop?display_name=tag&style=flat&color=007AFF" alt="最新リリース" /></a>
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases"><img src="https://img.shields.io/github/downloads/gamepadly/gamepadly-desktop/total?label=downloads&style=flat&color=007AFF" alt="総ダウンロード数" /></a>
  <a href="#クイックスタート"><img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-1C1C1E?style=flat" alt="Windows 10 / 11 x64" /></a>
  <a href="./LICENSE"><img src="https://img.shields.io/badge/license-MIT-34C759?style=flat" alt="MIT ライセンス" /></a>
</p>

<p align="center">
  <a href="./README.md">English</a> ·
  <a href="./README.zh-CN.md">简体中文</a> ·
  <strong>日本語</strong>
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><strong>最新版をダウンロード</strong></a> ·
  <a href="https://gamepadly.com/ja/desktop">日本語ガイド</a> ·
  <a href="https://gamepadly.itch.io/gamepadly-desktop">itch.io（ミラー・任意支援）</a> ·
  <a href="./SECURITY.md">セキュリティ</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./assets/hero-ja-dark.png" />
    <source media="(prefers-color-scheme: light)" srcset="./assets/hero-ja-light.png" />
    <img src="./assets/hero-ja-light.png" alt="Gamepadly Desktop 日本語メイン画面：Joy-Con 2 ペアリングガイドと光学マウス接続状態" width="860" />
  </picture>
</p>

## インタラクティブ・ペアリングガイド

アプリ内のコントローラーカードを選ぶと、**Switch 2 Pro**・**Switch Pro**・**Joy-Con 2（L + R）** それぞれのシンクロボタンの位置と LED 点滅パターンをベクターアニメーションで直感的に確認できます。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./assets/pairing-guides-ja-dark.gif" />
    <source media="(prefers-color-scheme: light)" srcset="./assets/pairing-guides-ja-light.gif" />
    <img src="./assets/pairing-guides-ja-light.gif" alt="Switch 2 Pro、Switch Pro、Joy-Con 2 の 3 種類のペアリングガイドアニメーション" width="860" />
  </picture>
</p>

## クイックスタート

1. **ダウンロード**：**[Latest Release](https://github.com/gamepadly/gamepadly-desktop/releases/latest)** から `GamepadlyDesktop.exe` を取得します（`.NET` ランタイム同梱の単一実行ファイル。ドライバ同梱のオフラインインストーラー `GamepadlyDesktop-Setup.exe` も用意しています）。
2. **仮想 USB ドライバの導入（初回のみ）**：アプリ内の **ドライバー導入** をクリックすると、固定 SHA-256 で検証した上で Microsoft WHQL 署名済みのオープンソースドライバ `usbip-win2` をサイレント導入します。*初回導入後は PC の再起動が必要になる場合があります。*
3. **コントローラーを接続**：
   - **Switch 2 Pro（無線 BLE / USB-C）**：上部の **シンクロボタン** を上部ランプが点滅するまで長押しし、アプリで **接続**（または **スキャン**）をクリックします。Windows の標準 Bluetooth 設定からペアリングする必要がなく、Switch 2 本体とのペアリング情報も上書きされません。USB-C 接続時は、Steam がインターフェースを占有しないよう事前に Steam を終了してください。
   - **Joy-Con 2（無線 BLE 専用：L + R 合体 / 横持ちモード / 光学マウス）**：L・R を本体から外し、**側面シンクロボタン** を順次または同時に長押しして **接続** をクリックします。2 本合体、片手の **横持ちモード**、片側の途中参加・再接続に加え、アプリ内の **光学マウス** トグルでマウス操作を切り替えられます。
   - **Switch Pro（初代・クラシック Bluetooth / USB-C）**：初めてペアリングするときは、上部の **シンクロボタン** を長押しして **接続** をクリックします。Windows でペアリングし直すときは、シンクロボタンを長押しして **スキャン** をクリックし、**SYNC** と表示された対象のコントローラーを選んで **接続** をクリックします。ゲーム機とのペアリングを維持するには USB-C で接続してください。古い Bluetooth 検出情報は除外され、SPI の補正データは読み取り専用で使用されます。
4. **出力モードを選ぶ**。機種ごとに出力設定を保存します。Switch 2 Pro と初代 Switch Pro はそれぞれ同じ機種として出力されます。どの機種でも **Switch Pro** と **Xbox 360（XInput）** を選べます。入力の確認には [gamepadly.com/ja](https://gamepadly.com/ja) をご利用ください。

Joy-Con 2 は初期設定で「左右別々」の **Joy-Con 2** が選択されています。左右が別々のデバイスとして認識され、片方だけでも使えます。初代にのみ対応するエミュレーターでは **Joy-Con（エミュレーター向け）** を選んでください。どちらもスティック、SL・SR ボタン、モーション操作、振動が左右で独立しており、対応エミュレーターのネイティブ USB / SDL 入力でそのまま使えるため、DSU ポートの設定は不要です。1 台のコントローラーとして使うには、「左右をまとめる」から **Switch 2 Pro**、**Switch Pro**、**Xbox 360** のいずれかを選びます。いずれも片方だけ接続すると横持ちに切り替えられます。右の C ボタンは、Joy-Con 2 または Switch 2 Pro で出力すると独立したボタンとして使えます。

## 主な機能

| 機能 | 内容 |
| :--- | :--- |
| **Switch 2 Pro（BLE / USB-C）** | Windows 標準 WinRT BLE・WinUSB/HID 接続、読み取り専用 SPI スティック補正、`0..9` バッテリー残量表示、GL・GR・C ボタンの個別出力と割り当て、本体ペアリング維持 |
| **Joy-Con 2（L + R・光学マウス）** | 片方だけの横持ちや左右同時接続に対応。もう片方は後から接続できます。左右それぞれを光学マウスとして使えます。移動量を 5 ms 間隔で補間し、手を止めるとカーソルもすぐに止まります。机との距離とレールの向きで誤操作を防ぎます。 |
| **Switch Pro 初代（Bluetooth / USB-C）** | アプリ内クラシック Bluetooth 検索・ペアリング（古い Windows キャッシュを除外）および USB-C HID 接続、読み取り専用 SPI スティック・IMU 補正 |
| **ペアリングガイドアニメーション** | Switch 2 Pro（無線・USB-C）・Switch Pro（無線・USB-C）・Joy-Con 2（無線）の操作手順をメイン画面内にベクターアニメーションで常時ガイド |
| **接続中の出力切り替え** | コントローラーを接続したまま切り替えられます。Xbox 360 モードでは ABXY の配置を位置またはボタンの表記に合わせられます |
| **6軸モーション &amp; HD振動** | 2 秒静止のジャイロゼロ点補正、Switch Pro から Switch 2 / Joy-Con 2 へのリアルタイム HD振動変換、XInput 振動合成（安全振幅上限および終了・スリープ時の無振動停止パケット送信付き） |
| **アンチチート自動解除** | VALORANT や League of Legends などの厳格なカーネルアンチチート搭載タイトルの起動を検知すると、仮想 USB コントローラーを自動切断・解放し、起動中の再接続を防止 |
| **10 言語 UI・診断ログ・自動更新** | 日本語を含む 10 言語 UI、PC スリープ時の自動切断保護、ローカルローテーションログ（`%LocalAppData%\GamepadlyDesktop\desktop.log`）、SHA-256 検証付きアップデート |

**Switch 2 Pro** モードでは、対応ソフトで GL・GR・C をそれぞれ独立したボタンとして使えます。**Switch Pro** または **Xbox 360** モードでは「追加ボタンの割り当て」で、C に R3 を割り当てるなどの設定ができます。キャプチャーボタンを割り当てられるのは Switch Pro モードのみです。Switch 2 Pro モードに戻すと割り当ては無効になりますが、設定は残ります。3.5 mm 端子からの音声出力には対応していません。

## 安全性とプライバシー

- **読み取り専用・モーター保護**：コントローラーの Flash や NVRAM へ一切書き込まず、切断・スリープ・アプリ終了時は必ず振幅ゼロの停止パケットを送信します。Switch 2 Pro / Joy-Con 2 の無線 BLE および全モデルの USB-C 接続ではゲーム機本体とのペアリングを維持できます。Switch Pro（初代）のクラシック Bluetooth 接続では Windows 標準のペアリングを行うため、本体への登録が上書きされます（登録を残すには USB-C で接続してください）。
- **ローカルループバック限定・テレメトリなし**：内蔵 USB/IP サーバーは `127.0.0.1` のみにバインドされ、利用統計を一切送信しません。任意のアップデート確認は GitHub Releases への HTTPS 参照のみで、アプリ内から無効化できます。
- **未署名バイナリの警告（SmartScreen）**：配布バイナリ（約 82 MB、.NET 10 同梱）は現在コード署名証明書を付与していません。初回起動時に警告が出た場合は **詳細情報 -> 実行** を選ぶか、`SHA256SUMS.txt` を照合・ソースからビルドしてご利用ください。
- **Switch 2 Pro と Joy-Con 2 の Bluetooth 接続**　Windows 11 では 133 Hz を目標に、コントローラーごとに 7.5 ms の接続間隔を要求します。要求が通らない場合や、入力が遅い、または不安定な状態が続く場合は、その機器だけ Windows のプリセットに切り替わります。Joy-Con 2 は左右を 1 台の仮想コントローラーとして使う場合も、左右別々に実測値が表示されます。
- **診断ログ**　`%LocalAppData%\GamepadlyDesktop\desktop.log`（ポータブル版は実行ファイルと同じフォルダー）で `[BLE] FD2`（Switch 2 Pro）、`[JC2-L] FD2`（左）、`[JC2-R] FD2`（右）を検索すると、実際の接続間隔（`interval`）と 1 秒あたりの有効なレポート数（`parsedHz`）を確認できます。ログを共有する前に、デバイスのアドレスを伏せてください。
- **詳細な脅威モデル**：ドライバ検証・アップデート検証・脆弱性報告については [`SECURITY.md`](./SECURITY.md) を参照してください。

<details>
<summary><strong>仕組み・ポータブルモード・ハッシュ検証・アンインストール</strong></summary>

```text
Switch 1 Pro / Switch 2 Pro / Joy-Con 2 (WinRT BLE / Classic BT / USB-C)
  └─► Gamepadly Desktop (単一トレイ常駐プロセス、127.0.0.1 USB/IP v1.1.1 サーバー)
        ├─► usbip-win2 (Microsoft WHQL 署名、BSD-2-Clause 仮想 USB ドライバ)
        │     ├─► 仮想 Switch 2 Pro (057E:2069、Switch 2 Pro または左右の Joy-Con 2 を 1 台として使用)
        │     ├─► 仮想 Joy-Con 2 (L 057E:2067 / R 057E:2066)
        │     ├─► 仮想 Joy-Con   (L 057E:2006 / R 057E:2007)
        │     ├─► 仮想 Xbox 360 (045E:028E -> Windows xusb22.sys / XInput)
        │     └─► 仮想 Switch Pro (057E:2009 -> Steam・SDL・エミュレーター・WebHID)
        └─► Joy-Con 2 光学マウス（BLE の移動量 -> 約 200 Hz / 5 ms の Windows マウス入力）
```

- **ポータブルモード**：通常、`GamepadlyDesktop.exe` は Windows 11 のトレイアイコンを 1 つに保つため `%LocalAppData%\Gamepadly\Desktop\` へ自動配置されます。現在のフォルダでそのまま動かす場合は、EXE と同じ場所に空の `gamepadly-desktop.portable` ファイル（または専用フォルダ内に `portable`）を置くか、`--portable` オプションを付けて起動してください。
- **SHA-256 検証**（リリースページの `SHA256SUMS.txt` と比較）：
  ```powershell
  (Get-FileHash .\GamepadlyDesktop.exe -Algorithm SHA256).Hash.ToLowerInvariant()
  ```
- **アンインストール**：トレイメニューから終了し、`%LocalAppData%\Gamepadly\Desktop\` と `%LocalAppData%\GamepadlyDesktop\` を削除します（Setup 版は **Windows 設定 -> アプリ** から削除可能）。仮想ドライバも削除する場合は、**Windows 設定 -> アプリ** から **USBip** をアンインストールしてください（直前に仮想コントローラーを使用していた場合は先に PC を再起動してください）。

</details>

<details>
<summary><strong>ソースからのビルド・CLI・ディレクトリ構成</strong></summary>

Windows 10（Build 19041 以降）または Windows 11 x64 と [.NET 10 SDK](https://dotnet.microsoft.com/) が必要です。

```powershell
# 全ユニットテストおよびループバックプロトコルテストを実行（実機コントローラー不要）
dotnet test

# デスクトップアプリまたは CLI を起動
dotnet run --project src/Gamepadly.Desktop.App
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller pro2 --output pro1 --gl l3 --gr r3 --c plus
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller joycon2 --output joycon1
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller joycon2 --output pro2

# 単一ファイル EXE をビルド（-SkipInstaller を外すと Inno Setup 6 でインストーラーも生成）
.\installer\build-installer.ps1 -Version <version> -SkipInstaller
```

Setup の動作確認には、GitHub Actions で [Build & Release](./.github/workflows/ci-release.yml) を手動実行します。[インストーラーのテスト](./installer/test-setup.ps1)では、一時的な Windows 仮想マシンで USBip の導入、旧版からの更新、ドライバーのインストール失敗時の動作、Desktop のアンインストールを確認します。手動実行でリリースが公開されることはありません。

- `src/Gamepadly.Desktop.Core/`：プロトコル解析、Joy-Con 2 光学マウス・ペアリングガイド仕様、SPI 補正、HD振動変換、仮想 HID ステートマシン、ループバック USB/IP サーバー
- `src/Gamepadly.Desktop.Platform/`：WinRT BLE、クラシック Bluetooth、WinUSB/HID、ドライバー管理、プロセス検出、ログ、マウス入力
- `src/Gamepadly.Desktop.Ui/`：WPF テーマ、アイコン、ペアリングアニメーション
- `src/Gamepadly.Desktop.Windows/`：ブリッジ接続、設定、自動更新
- `src/Gamepadly.Desktop.App/`：WPF 常駐アプリ
- `src/Gamepadly.Desktop.Cli/`：診断・自動化向け CLI（`doctor`、`scan`、`run`）
- `installer/`・`tests/`：Inno Setup ビルドスクリプトおよび xUnit / 統合テスト

移行時は対象のプロジェクトを参照し、通信とドライバーの名前空間の先頭を `Gamepadly.Desktop.Windows` から `Gamepadly.Desktop.Platform` に、ペアリング用コントロールは `Gamepadly.Desktop.App` から `Gamepadly.Desktop.Ui` に変更します。アイコンには `Gamepadly.Desktop.Ui.Branding.AppIconFactory` を使用し、呼び出し元を再ビルドしてください。

</details>

---

Gamepadly Desktop は完全無料・広告なし・MIT オープンソースで提供しています。PC でのコントローラー接続に役立ったら、このリポジトリに **Star** を付けていただけると他のプレイヤーも見つけやすくなります。**[itch.io](https://gamepadly.itch.io/gamepadly-desktop)** からの任意のご支援は、新しいコントローラー実機の検証費用に充てられます。

**[Gamepadly](https://gamepadly.com/ja)** エコシステム · [`@gamepadly/sdk`](https://github.com/gamepadly/gamepadly-sdk) · [MIT ライセンス](./LICENSE)（[`NOTICE.md`](./NOTICE.md)）
