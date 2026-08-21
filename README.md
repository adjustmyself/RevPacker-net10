# RevPacker

依 Mercurial（TortoiseHg）版控號，把要上機的更新檔打包成「依站台切好的資料夾」。

解決兩件事：

1. `.hgignore` 通常排除 `bin/`，DLL 不在版控裡。只要異動包含 `.cs`，就得改帶各站台 `bin` 下已 compile 好的 DLL；共用類別庫往往被十幾二十個專案引用，人工很容易漏站。
2. `Web.config` 直接覆蓋正式機會出大事、版控刪除的檔案上機後常忘記刪 —— 這兩類一律不進包，改寫進報告。

適用於 .NET Framework 時代、以 Mercurial 管理、用「複製檔案上 IIS」方式部署的多站台方案。

## 用法

雙擊 `bin\Release\net10.0-windows\win-x64\publish\RevPacker.exe`，是個視窗程式。

1. **專案** — 左邊清單點一下就切換。下方「新增／編輯／刪除」管理清單，可自訂顯示名稱。選資料夾時選到子目錄會自動往上找含 `.hg` 的那一層。
2. **版控號** — 填 `234` 或 `230:234`（含頭含尾），按「讀取異動」。
3. **站台** — 打勾要帶 DLL 的站台，右邊即時顯示打包內容與警告。
4. **輸出到** — 預設 `output\<專案名>\<日期>_r<區間>`，可改。
5. 按「**開始打包**」。

## 專案記憶

每個專案各自記住自己的操作習慣，存在 `%APPDATA%\RevPacker\settings.ini`（重建 bin 不會弄丟）：

| 記住的東西 | 說明 |
|---|---|
| 上次用的專案 | 下次開啟直接回到它 |
| 版控號 | 切換專案時自動帶回該專案上次填的 |
| 輸出位置 | 只記「上層資料夾」，日期與版控號每次重算，不會留下過期路徑 |
| 勾選的站台 | 見下方規則 |
| pdb / 略過 DLL 檢查 | 各專案獨立 |

站台記憶的規則：**只還原「上次見過、而且被你取消勾選」的站台**。這次才新出現的站台一律走預設值，免得舊記憶把新站台悄悄吃掉沒帶到。設定檔裡的 `sites=` 是上次打勾的、`knownsites=` 是上次出現過的全部候選，靠這兩份差集判斷。

編輯專案時若改掉路徑，站台記憶會一併清空（換了 repo，舊的站台名沒有意義）。

也可以帶參數啟動（做桌面捷徑用），版控號和 repo 路徑順序不拘，帶了版控號就會自動讀取：

```bash
RevPacker.exe 230:234 "D:\repos\MySolution"
```

## 打包前務必先 build

工具會比對 DLL 檔案時間與本次異動原始碼的檔案時間，DLL 較舊就擋下打包，內容顯示在右下「需人工處理」：

```
【DLL 過舊】請先 rebuild：
  - App.Web\bin\App.Core.dll 建置於 08/06 17:49，但 App.Core\ViewModel\OrderData.cs 是 08/07 17:10
```

確定要照舊打包，勾「略過『DLL 比原始碼舊』檢查」。

「需人工處理」下方有兩顆按鈕縮短這段來回：

* **開啟方案…** —— 從有問題的 DLL 反查它的 csproj，用 `SolutionFinder.FindFor` 往上找到含它的 `.sln` 用 VS 開啟。
  一個 repo 底下擺十幾個 `.sln` 很常見，所以優先挑「內容真的有引用這個 csproj」的那個，都對不上才退而求其次取最近的；
  對得上多個就列出來讓使用者挑，不猜。沒有任何 DLL 有問題時改列出本次異動碰到的專案。
* **重新檢查** —— 只重跑 `BuildDllPlan()`（重讀 DLL 與原始碼的檔案時間）和 `RefreshUnbuilt()`，不重跑 hg。
  版控區間沒變，重讀要好幾秒又會把勾選重置掉。`RefreshUnbuilt` 刻意只更新旗標不動 `Selected` ——
  這時候的勾選是使用者自己決定的。

**工具不會替你 build。** 這兩顆按鈕是刻意停在「幫你找到方案、幫你重驗」為止：
目標專案是舊式 csproj + ASP.NET Web Application + `packages.config`，`dotnet build` 建不起來（要 VS 的 MSBuild 和 `nuget restore`）；
更重要的是每個網站專案的 `OutputPath` 都是 `bin\`，工具一旦自己 build 就是在寫它等一下要讀 DLL 的那個資料夾，
build 失敗會留下半新半舊的 bin，而時間檢查對「已經更新到」的那幾顆會過關。
而且「DLL 過舊」檢查的目的本來就不只是讓檔案時間變新，是要你回 VS 重 build **並且再測一次**。

## 站台勾選

**勾選只決定 DLL 要放進哪些站台的 bin；靜態檔一律照所屬站台複製，不受勾選影響。**

* 純類別庫不會出現在清單裡 —— 它們沒有部署目標，DLL 是靠相依關係塞進各站台 bin。判定方式是「目錄下有 `Web.config`，或 `OutputType` 是 Exe」。
* 標「⚠未建置」的站台 bin 裡找不到需要的 DLL（通常是從沒在本機 build 過），預設不勾。
* 名稱以 `*.task.*` 開頭的主控台程式預設不勾（這類排程程式通常另外更新）。
* 相依關係是解析 `.csproj` 的 `ProjectReference` **遞迴推導**，不是寫死的 —— 網站專案之間互相參考的情況比想像中多，寫死很容易漏。
* 底下有「全選 / 全不選 / 只選有異動的」三顆快速鍵。

## 輸出

```
output\MySolution\20260807_r230-234\
├─ _打包報告.txt
├─ App.Web\
│  ├─ bin\App.Core.dll
│  ├─ Views\Order\Detail.cshtml
│  └─ Content\site.css
└─ App.Cms\
   ├─ bin\App.Cms.dll
   └─ Views\Order\Input.cshtml
```

站台資料夾內是**站台根目錄起算**的相對路徑，上機時直接對著 IIS 站台根覆蓋。

`_打包報告.txt`（UTF-8 with BOM）最上方是「需人工處理」區：config 異動、需刪除的檔案、需先執行的 SQL、缺檔或過舊的 DLL。**上機前先看這一段。**

## 檔案分類規則

| 類別 | 處理 |
|---|---|
| `.cshtml .js .css .png` 等靜態檔 | 複製到站台資料夾 |
| `.cs .vb .edmx .resx` | 不複製原始碼，改帶 DLL |
| `App_GlobalResources` / `App_LocalResources` 下的 `.resx` | 例外，當靜態檔複製（ASP.NET 執行期編譯） |
| `.config`（Web.config、*.dll.config…） | 不複製，報告警告 |
| `App_Data\Logs\`、`SmtpErrorLogs\`、`.log` | 不複製（執行期記錄，覆蓋會蓋掉正式機的紀錄） |
| `App_Data\` 底下的非 `.xml` 檔 | 不複製（執行期資料） |
| `.sql` | 不複製，報告提醒先執行 |
| `.csproj .sln .user`、`package.json` 等 | 排除 |
| 不在任何專案目錄下的檔 | 排除，列入報告 |
| 版控刪除 (R) | 不進包，報告列出上機後要手動刪 |

## App_Data 與記錄檔

`App_Data` 裡常常混著兩種性質完全不同的東西：

* **XML 文件檔要上機**。Web API 專案的 `<DocumentationFile>` build 產物（例如 `App_Data\XmlDocument.xml`）Swashbuckle 會在執行期讀取，沒帶上去 Swagger 頁面就沒有 API 說明文字。所以 `App_Data` 底下只放行 `.xml`。
* **`App_Data\Logs\*.txt` 絕對不能上機**。這類執行期記錄檔常常會不小心被 commit 進版控，複製上去就會覆蓋正式機的紀錄。

判斷方式是 `FileClassifier.RuntimeDirs` 的**明確目錄清單**，不是「資料夾名稱含 log」的萬用比對 —— 專案裡 `Views\SystemLog`、`Views\SystemLog\LoginLog`、`Scripts\custom\SystemLog`、`Views\Login`、`Logics\` 這種名字帶 log 卻必須上機的東西非常多，用萬用比對會整批誤殺。要加新目錄請先確認它真的是程式在執行期寫出去的（例如追到那段 `Server.MapPath` 的程式碼）。

## 重複打包到同一個資料夾

目標資料夾已經有東西時會先問，不會默默動手。三個選項的差別很重要：

| 選項 | 行為 |
|---|---|
| **覆蓋同名檔案** | 逐檔覆蓋（`File.Copy(..., overwrite: true)`），**資料夾不會清空**，原有的其他檔案保留 |
| **⚠ 清空後重建** | 先刪光資料夾內容再打包，內容完全對應這次的版控範圍。不可逆 |
| **另建新資料夾** | 自動改用 `_2`、`_3`…，原資料夾完全不動 |

平常兩次打包的版控範圍相同時「覆蓋」就夠了。**版控範圍不同又輸出到同一個資料夾時要選「清空後重建」** —— 否則資料夾裡會是兩次的聯集，但 `_打包報告.txt` 每次完全重寫、只描述最後一次，上機的人照報告核對會對不起來。

清空前 `Packager.ValidateClearTarget` 會擋掉這些目標，擋到就直接拒絕：

* 磁碟根目錄、路徑層數少於 3 層
* 和版控工作目錄重疊的任何路徑（含上層與底下）
* 底下有 `.hg` 或 `.git` 的資料夾
* Windows／System／Program Files／使用者家目錄／桌面／我的文件，以及它們的上層

另外資料夾裡沒有 `_打包報告.txt` 時（代表多半不是 RevPacker 產生的）會再確認一次，預設按鈕是「否」。

## 打包前的預檢

`Packager.Validate` 會在**動手複製之前**把整份清單驗過：來源檔存不存在、目標路徑會不會超過 Windows 260 字元上限。有問題就一次列出全部並中止，不會留下打包到一半的資料夾（上機的人分不出哪些檔案是齊的）。

## 編碼

Mercurial 的**檔名**是以本機編碼（cp950）的原始位元組存放並原樣輸出，不受 `HGENCODING` 影響；**commit 訊息**則會依 `HGENCODING` 轉成 UTF-8。所以 `HgClient` 取的是原始 bytes，路徑用本機編碼解、訊息用 UTF-8 解。改動 `HgClient` 時別把這兩者混在一起。

## 換圖示

替換 `RevPacker.ico` 再重新建置就好，程式碼不用動。它同時被兩個地方用到：

* `RevPacker.csproj` 的 `<ApplicationIcon>` → exe 在檔案總管／捷徑上的圖示
* `<EmbeddedResource>` → `MainForm.LoadAppIcon()` 讀出來給視窗標題列和工作列用

`.ico` 請包含多個尺寸（16／24／32／48／64／128／256），Windows 會依情境挑合適的那張；只有單一大尺寸的話小圖會被硬縮、糊掉。目前這個是 32bpp BMP frame 的多尺寸 ico，約 364 KB。

## 給別人用

複製 **一個檔** 到對方機器上任一資料夾即可：

```
RevPacker.exe        ← 約 49 MB，執行階段和說明檔都在裡面
```

自封裝發行，對方**不必先裝 .NET**。`使用說明.md` 已嵌進 exe，功能表「說明 → 使用說明」會解到
`%TEMP%\RevPacker\` 再開（每次覆蓋，所以換版之後開到的一定是新的那份）。
`使用說明.md` 是寫給使用者看的（README 這份是寫給改程式的人看的），改完要重新 publish 才會生效。

對方機器上的前提是 **TortoiseHg** 和 **本機有整份方案且 build 過**（DLL 是從各站台 `bin` 拿的）。
hg.exe 不在預設路徑時，`Settings.FindHg` 會再掃 `PATH`；都找不到就在「讀取異動」當下跳出來讓他指定，
也可以從功能表「設定 → Mercurial（hg.exe）路徑…」改。選到的檔案會用 `HgClient.ProbeVersion`
跑一次 `hg version` 驗過才存 —— 不然使用者很容易選到 `thg.exe`，錯誤要拖到讀取時才爆。

散佈時的兩個實務注意事項：

* **版本號在 `RevPacker.csproj` 的 `<Version>`**，顯示在標題列和「說明 → 關於」。改版記得動它，
  否則別人回報問題時分不出手上是哪一版。「關於」裡同時列出 exe 路徑、hg 路徑、設定檔位置，遠端問診用。
* **exe 從郵件／網路磁碟下載會被 Windows 封鎖**（MOTW），要教對方右鍵 →「內容」→「解除封鎖」。
  放在內網共用資料夾讓人複製走比較不會遇到。建議每版一個資料夾、不要原地覆蓋 ——
  直接從共用資料夾執行的話，你要重新建置時 exe 會被鎖住。

預設輸出位置是 exe 旁邊的 `output\`，但 `Settings.DefaultOutputRoot` 會先試寫一個暫存檔；
不可寫（放在 Program Files 或唯讀共用資料夾）就退到「我的文件」底下的 `RevPacker\output`。

## 建置

開發時：

```bash
dotnet build RevPacker.csproj -c Release
```

要給別人的那一份：

```bash
dotnet publish RevPacker.csproj -c Release
```

產物是 `bin\Release\net10.0-windows\win-x64\publish\RevPacker.exe` 一個檔，約 49 MB。
WinForms、.NET 10 LTS、win-x64、自封裝（self-contained）、單一檔案、有壓縮、**不 trim**
（WinForms 靠反射，trim 會把東西剪掉）。需要 .NET 10 SDK 才能建置，執行端不用。

### 從 .NET Framework 4.8 搬過來時踩到的四件事

這份是由 net48 版改寫的，以下都是換框架必然會壞、但不會有編譯錯誤的地方：

* **`Encoding.Default` 換掉了。** net48 上它是本機 ANSI（繁中 = cp950），.NET Core 之後
  一律是 UTF-8，而且舊碼頁整組不預載。hg status 印出來的檔名和 `.sln` 裡的專案路徑都是
  cp950 位元組，照舊寫法會整份清單變亂碼。改走 `AnsiEncoding.Current`（見 `AnsiEncoding.cs`），
  它會註冊 `CodePagesEncodingProvider` 再依 `GetACP()` 取碼頁。
* **`Assembly.Location` 在單一檔案發行會是空字串**，「關於」裡的程式路徑會變空的。
  改用 `Environment.ProcessPath`（`AppInfo.ExePath`）。`AppContext.BaseDirectory` 不受影響，
  單一檔案下仍然是 exe 所在資料夾，所以 `Settings.DefaultOutputRoot` 沒動。
* **DPI 模式預設變了。** net48 沒 manifest 時是 DPI unaware，整張視窗由 Windows 點陣放大；
  .NET 的 WinForms 預設 SystemAware，字會照 DPI 變大但這支程式寫死像素的欄高不會，
  在 125%／150% 螢幕上會被裁掉。csproj 用 `<ApplicationHighDpiMode>DpiUnaware` 維持原樣。
  哪天把版面改成會跟著縮放，再換成 `SystemAware` 或 `PerMonitorV2`。
* **`SatelliteResourceLanguages` 要設。** 不設的話框架的各語系 resources 會以資料夾形式散在
  exe 旁邊，就不是單一檔案了。介面文字本來就全寫死在原始碼，只影響框架自己的例外訊息語系。

原始碼分工：`MainForm.cs` 只管介面，`ProjectDialog.cs` 是新增/編輯專案的小視窗，`OutputExistsDialog.cs` 是資料夾已存在時的三選一視窗，`Settings.cs` 管專案清單與記憶，`PackSession.cs` 是與介面無關的核心流程（分析 → 勾選 → 產 DLL 清單 → 打包），`HgClient` / `ProjectGraph` / `FileClassifier` / `Packager` 各管一段。要換介面或加回命令列模式，改 `MainForm` 就好。

介面上兩個踩過的坑，改的時候留意：

* **絕對座標配 `Anchor` 會算錯基準**（控制項加進去時父容器還沒定尺寸），右側按鈕會被推到視窗外。版面一律用 `TableLayoutPanel`。
* **`ComboBox.Text` 在 handle 建立前設定會被 `SelectedIndex` 蓋掉**，所以啟動參數要在 `Shown` 事件裡才套用。
