# 拾音 Shiyin：任務

> 只列還沒完成的任務。做完、照「驗證」實際跑過，就從這裡刪掉，跑了什麼、結果如何寫在 commit 訊息。
> 舊的任務和驗證紀錄都在 git：3.4.0 以前 `git show b621ed6:docs/tasks.md`（requirements、design 裡的舊任務編號都指那一份）；Windows 版的 W0～W9（含 T-W#）`git show 0419550^:docs/tasks.md`；2026-11-29 整理前（等使用者在真的電腦上點、等回報者回覆的那些）`git show ac1c30b:docs/tasks.md`。
>
> - `[ ]` 還沒做；`[~]` 程式完成，剩下的驗證要等使用者
> - 新任務照 SDD：先寫進 `requirements.md`、改 `design.md`，再加到這裡
> - 需求見 `requirements.md`，設計見 `design.md`（以下簡稱 §），Windows 見 `design-windows.md`

## 拾音雲端（R136、R137，design §109、design-windows §11.67）

Mac、Windows 的帳號（拾音雲端／公司的伺服器／只用這台電腦）、方案和用量、額度用完、分享的密碼連結和只能看都做完了，接假的雲端（`scripts/dev/fake-cloud-server.py`）驗過；剩下等伺服器和上線。

- [ ] **CA6 伺服器那邊**（私人伺服器專案的雲端版，另一個 session）：§109.2 的 API（雲端版的 `info.cloud`、`account`、`X-Shiyin-Workspace`、`quota_exceeded` 的欄位；公司版、雲端版的 `linkAccess`、`viewOnly`、密碼連結和 `X-Shiyin-Share-Password` 的百分比編碼）。驗證：Mac DEBUG（`-cloudServerURL`）、Windows 虛擬機（`--set cloudServerURL=`）接真的雲端伺服器走一次引導、舊用戶的彈窗、帳號頁、額度用完、分享、從連結匯入。
- [ ] **雲端上線**（R136.8、R136.9）：Mac `CloudService.released`、Windows `CloudService.Released` 改成 true，`defaultURL`／`DefaultUrl` 換成定下來的網址（伺服器專案 Q8）；官網的隱私段落、使用說明加拾音雲端（website.md 先寫）。驗證：正式版（不帶 DEBUG 參數）的引導有帳號那一步、舊用戶跳一次彈窗；`node site/build.mjs` 建得起來。

## 使用說明、官網

- [ ] **Windows 的官網截圖**：Mac 的已經照 website.md §16.5 重拍；Windows 版用同一份示範會議（`scripts/dev/site-shots/make-demo-*.py`）在虛擬機重拍（150%、`C:\ShiyinDemo`，website.md §16.4），分享預覽圖（`site/og.html`）跟著重產、`?v=` 加一。驗證：`node site/build.mjs` 建得起來、Windows 頁中英日看過。

## 下一版（5.5.2）

- [ ] **發布**：等「企業伺服器關掉轉錄」（SM1w）弄完一起出，版本號那時再改（Windows 有沒有要出看 SM1w）。Mac 的發布說明要有這幾條：
  - 錄音時選單列的麥克風指示燈不再一直亮了又滅：線上會議的軟體開始或結束通話、換輸出裝置時，麥克風照常收音，不會重新連接（R74.8，GitHub #37、#34）
  - 修正：用內建麥克風開線上會議時（會議軟體開著系統的回音消除），麥克風那一軌可能錄不到聲音（§50.6）
  - 設定 → 一般多了「在 Dock 顯示拾音」：關掉後，沒有開著拾音的視窗時只留選單列的圖示（R141，GitHub #36）

  驗證：v5.5.1 到 da7dec7 的麥克風、Dock 圖示 2026-11-30 已經跑過 code review 並修完，發布前對之後的提交（含 SM1）再跑一次；`node site/build.mjs --releases <加上新版的 JSON>` 建得起來。
- [ ] **發布後回 GitHub**：#37、#34 說已經在新版推出、請更新（#34 可以關，#37 等回報者回答是哪個會議軟體、內建還是藍牙）；#36 說設定在「一般 → 在 Dock 顯示拾音」、關閉。

## 發布後

- [ ] **回覆 GitHub #31**（smilehappy126）：詞彙表的群組（R126）、轉錄時先放有關的詞（R124）都做好了，說是哪一版。
- [~] **GitHub #37 藍牙耳機實測**（§50.6）：麥克風改用 IO proc，這台 Mac 能測的都驗過（換預設輸入、別的 app 開關語音處理、改取樣率、換麥克風）。剩 AirPods 這類藍牙耳機：當麥克風錄音、錄音中切換通話模式、拔掉，要使用者或回報者實測。驗證：錄音中選單列的麥克風指示燈不閃、log 沒有一直出現 `microphone interrupted`、錄音檔的麥克風聲道連續。

## Developer ID 簽章（R140，design §112）

- [ ] **DV0 帳號、憑證、金鑰**（使用者）：帳號啟用後把 Team ID 填進 §112.1、§112.3；Xcode 建「Developer ID Application」憑證；App Store Connect 建 API 金鑰、`notarytool store-credentials shiyin-notary`。放進 GitHub secrets 要使用者同意。驗證：`security find-identity -v -p codesigning` 看得到 Developer ID；`xcrun notarytool history --keychain-profile shiyin-notary` 不報錯。
- [ ] **DV1 過渡版的 app 內更新**（§112.3）：`checkSignature` 也接受 Developer ID 的條件，跟下一次發布一起出。驗證見 §112.3（DEBUG 用 Developer ID 簽的假新版裝得上，ad-hoc 和別的 Team ID 簽的被擋）。
- [ ] **DV2 簽章、公證**（§112.2）：`build-app.sh`、`make-dmg.sh`、`release.yml`、`Resources/Shiyin.entitlements`、`export-signing-cert.sh --devid`、`scripts/ci/` 匯入 Developer ID。驗證：本機 `make-dmg.sh` 的 DMG 照 §112.2 的 `spctl`、`stapler validate` 都過；Hardened Runtime 下 DEBUG `record-sim`、轉錄（Breeze、Qwen3-ASR）、說話者辨識照常；使用者用正式版真的錄一段（麥克風＋電腦聲音）、截一張圖；CI 手動執行一次（不發布）。
- [ ] **DV3 鑰匙圈換 service**（§112.4）：驗證見 §112.4（要使用者在電腦前按一次允許）。
- [ ] **DV4 權限的說明、安裝說明、官網**（§112.5、§112.6）：一次的提示；安裝說明 PDF 重產；website.md 先改再改官網。驗證：`seedfixtures` 的 DEBUG 第一次打開看到提示，按「知道了」後重開不再出現，沒完成引導的不出現；PDF 只剩拖進應用程式；`node site/build.mjs` 建得起。
- [ ] **DV5 發布**：過渡版發布 → usage_daily 大部分人升上去 → Developer ID 版（DV2～DV4）；發布說明寫要重新允許權限、從太舊的版本更新要到官網下載一次。驗證：發布後用瀏覽器下載 DMG，在另一個使用者帳號打開，不被擋。

## 企業伺服器關掉轉錄（R50.9、design §36.2）

- SM1 做好了（2026-11-30，見 commit 訊息）：Mac 用 DEBUG 版連本機伺服器驗過，Windows 跑過單元測試、整個方案編譯過
- [~] **SM1w Windows 的畫面**：虛擬機上登入公司伺服器，後台關掉伺服器轉錄後重新打開設定：「正式轉錄」沒有企業伺服器、帳號頁沒有「用企業伺服器轉錄」、說明改成「公司的伺服器沒有提供轉錄…」

## 等使用者決定

- [ ] **Windows 的程式碼簽章**（design-windows §14.1）：要不要用自己的名義申請 SignPath Foundation 的免費簽章（申請下來前 SmartScreen 顯示「不明的發行者」）；申請下來後 CI 簽安裝檔，更新加上「新版的簽署者跟目前的相同」（§14.2）。驗證：下載的安裝檔「內容 → 數位簽章」看得到簽章、SmartScreen 顯示發行者；簽署者不同的更新被拒絕。
