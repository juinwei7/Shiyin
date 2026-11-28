# 官網截圖用的示範會議（docs/website.md §16.5）：python3 make-demo-zh.py <輸出.json>，產生 fixtures 格式（shiyinctl seedfixtures 讀的那種）
import json, sys

SPK = {1: "林佳怡", 2: "陳志明", 3: "王建宏", 4: "張雅婷"}
# (說話者, 文字, 議題 key 或 None)；mark 是給紀錄引用時間點的名字
L = []
def say(s, text, mark=None): L.append((s, text, mark))

# 1 秋季新品配方與上市日期
say(1, "好，那我們開始。今天主要是確認秋季新品的上市時程，順便看一下行銷預算跟門市的準備狀況。", "start")
say(1, "先從產品開始。桂花拿鐵上週試喝的回饋大家應該都看過了，整體分數是四點三分，比夏季的檸檬冷萃還高。", "score")
say(2, "對，問卷裡面最多人提到的是香氣，很多人說聞起來很像小時候的桂花糕，這個可以直接拿來當廣告的切入點。", "aroma")
say(3, "不過門市那邊有反應，桂花糖漿如果照現在的比例，一杯要多壓兩下，尖峰時段會拖慢出杯速度。", "syrup")
say(1, "那糖漿可以先預調嗎？像我們做焦糖的方式，前一天晚上先調好一桶。")
say(3, "可以，我跟研發確認過，預調之後冷藏可以放三天，風味不太會跑掉。這樣出杯時間跟一般拿鐵差不多。", "premix")
say(1, "好，那桂花拿鐵的配方就這樣定案。栗子那款呢？", "recipe")
say(4, "栗子燕麥拿鐵的部分，供應商說原本那款燕麥奶十月會缺貨，建議我們改用 Oatly 的咖啡師版本。", "oatly")
say(2, "Oatly 其實不錯，品牌本身就有一群固定的粉絲，我們在 Instagram 上可以標注他們，說不定還能一起做聯名貼文。", "collab")
say(1, "成本差多少？")
say(4, "一杯大概多三塊錢，售價不變的話毛利會少一點，但還在我們抓的範圍裡面。", "cost3")
say(1, "好，那就改用 Oatly。接下來是上市日期，原本訂十月一號，建宏你那邊來得及嗎？", "useoatly")
say(3, "老實說有點趕。新品要做員工訓練，二十八間門市排下來至少要兩個禮拜，現在已經是九月二十一號了。", "training")
say(1, "那如果延到十月十五號呢？")
say(3, "十五號的話沒問題，訓練可以分兩梯，一梯先做北區，一梯做中南部。", "twobatch")
say(2, "延兩週對行銷也比較好，我們可以多兩個禮拜暖身，先在社群上做預告。", "warmup")
say(1, "好，那上市日期就從十月一號延到十月十五號，我會更新時程表，再通知各門市店長。", "date")
# 2 Instagram 與 KOL 宣傳預算
say(1, "接下來看宣傳。志明，你們的 Instagram 計畫大概是什麼方向？", "t2")
say(2, "我們想分兩段。第一段是十月一號到十四號的預告期，用 Reels 拍桂花從採收到做成糖漿的過程，偏品牌故事。", "reels")
say(2, "第二段是上市後兩週，主打門市體驗，找 KOL 到店裡拍開箱，再搭配限時動態的抽獎。", "kolvisit")
say(1, "預算你們估多少？")
say(2, "投放加上 KOL，總共大概抓八萬。其中廣告投放三萬，KOL 合作五萬。", "80k")
say(1, "八萬有點多。今年第四季還有聖誕檔期，我希望秋季這波先抓五萬就好。", "50k")
say(2, "五萬的話，KOL 就只能找中小型的帳號，大概一到五萬粉絲那種。")
say(4, "其實中小型的效果不一定比較差。上次夏季活動的數據，粉絲兩萬左右的帳號互動率反而最高，CPM 也比較便宜。", "cpm")
say(2, "對，這倒是。那我們就以中小型為主，挑五到六個跟咖啡、生活風格比較相關的帳號。", "pick")
say(1, "好，那 Instagram 宣傳預算先抓五萬，KOL 以中小型帳號為主。志明，你十月三號前可以給我投放計畫跟 KOL 名單嗎？", "budget")
say(2, "可以，三號前給妳。我會附上每個帳號過去三個月的互動數據。", "kollist")
say(3, "我補充一下，KOL 到門市拍的時候，可以先跟我們說是哪一間嗎？店長要排人力，不然尖峰時段很難配合拍攝。", "kolstore")
say(2, "沒問題，名單確定之後我會把預計去的門市跟時間一起列出來。")
say(1, "好。那 LINE 官方帳號這次要不要一起推？", "line")
say(2, "我覺得 LINE 可以，但要看 PayLink 那邊的活動怎麼設計，最好是同一個訊息一起發，不然會員會被洗版。", "lineview")
say(1, "好，這個等一下講 PayLink 的時候再一起討論。")
# 3 PayLink 會員點數活動
say(1, "雅婷，PayLink 的部分呢？", "t3")
say(4, "我們想在上市第一週做點數加倍。買秋季新品的會員，點數直接給兩倍，用來拉回最近三個月沒有消費的會員。", "double")
say(1, "這個成本有算嗎？")
say(4, "還在算。點數加倍本身成本不高，但要看會有多少人來兌換。我需要財務那邊給我上一季的兌換率，才能估比較準的數字。", "redeem")
say(3, "門市的 POS 要能辨識新品才能給兩倍點數吧？這個系統那邊要改嗎？")
say(4, "要改，不過只是新增一個商品分類的規則，IT 說大概兩天就能做完，十月十號前可以上線測試。", "posrule")
say(1, "好，那雅婷你先確認點數加倍的成本，下週二回報給我，我們再決定要不要做。", "costtask")
say(4, "好，下週二前給妳。如果成本太高，我也會準備一個備案，像是改成買新品送一張第二杯半價的券。", "backup")
say(2, "第二杯半價的券其實也很好推，在 Instagram 上比點數加倍更容易講清楚。", "halfprice")
say(1, "兩個方案都可以準備。那 LINE 官方帳號要不要一起推，就等雅婷的成本出來再決定。", "linewait")
say(4, "對，我也比較傾向等數字出來再說。不然先發了訊息，後面又改活動內容，會員會覺得很亂。")
# 4 門市 POS 點餐系統問題
say(1, "建宏，你剛剛提到 POS，最近門市是不是有反應點餐系統的問題？", "t4")
say(3, "對，這兩個禮拜有四間門市反應，中午尖峰的時候 POS 會當機，大概卡三到五分鐘才會恢復。", "crash")
say(3, "最嚴重的是信義店，上週五中午當了兩次，外面排了快二十個人，有客人直接走掉。", "xinyi")
say(1, "知道是什麼原因嗎？")
say(3, "還不確定。IT 初步懷疑是 Uber Eats 跟 foodpanda 的訂單同時進來，系統同步的時候卡住，但還沒有證實。", "cause")
say(4, "如果是外送訂單的問題，新品上市第一週訂單一定會變多，到時候可能會更嚴重。", "worse")
say(1, "這個一定要在上市前解決。建宏，你可以請 IT 在十月八號前查出原因嗎？", "postask")
say(3, "可以，我今天就跟 IT 約時間。如果十月八號還沒找到原因，我們先準備備用的 iPad，至少讓門市可以手動點餐。", "ipad")
say(1, "好，備用方案也要有。另外店長那邊，當機的時候要怎麼處理，有沒有 SOP？", "sop")
say(3, "目前沒有正式的 SOP，都是各店自己處理。我會整理一份，跟這次的新品訓練一起教。", "soptask")
# 5 試吃活動與門市人力
say(1, "最後一個，試吃活動。原本是想在上市當週，每間門市門口都擺試吃，大家覺得呢？", "t5")
say(3, "二十八間全部做的話，人力會很吃緊。我建議先挑兩間人流最多的門市試試看，有效果再擴大。", "twostores")
say(2, "我覺得信義跟中山很適合，平日的人流都很穩定，週末也有很多觀光客。", "xinyizs")
say(1, "好，那試吃活動先在信義、中山兩間門市辦。建宏，你那邊可以排人力嗎？", "tasting")
say(3, "可以，我會跟兩間店的店長確認班表，每個時段至少多排一個人負責試吃。", "shift")
say(4, "試吃的時候可以順便請客人掃 QR code 加入 PayLink，這樣也能幫會員數衝一點。", "qrcode")
say(2, "對，我們可以做一個小卡，一面是新品介紹，一面是 PayLink 的 QR code。", "card")
say(1, "很好，這個可以。那試吃的場地呢？信義店門口是商場的公共空間，要另外租借嗎？", "venue")
say(3, "要，商場那邊要申請，可能會有一筆場地費，這個要看是行銷出還是門市出。", "fee")
say(1, "這個我會再跟財務確認，下次會議再決定。", "feetask")
say(1, "好，那我們今天大概就到這邊。我總結一下：桂花拿鐵配方定案，栗子拿鐵改用 Oatly；上市日期延到十月十五號；Instagram 預算先抓五萬；試吃先在信義、中山辦。大家的待辦事項我會整理在會議紀錄裡，謝謝大家。", "wrap")

# 時間：中文每秒約 3.4 字，句子之間停 0.6～1.4 秒
segs = []; t = 3.0; marks = {}
import random
random.seed(7)
for i, (s, text, mark) in enumerate(L):
    dur = round(len(text) / 2.9 + 0.8, 1)
    start = round(t, 1); end = round(t + dur, 1)
    segs.append({"start": start, "end": end, "text": text, "lowConfidence": False, "speaker": s})
    if mark: marks[mark] = start
    t = end + random.choice([1.2, 1.6, 2.0, 2.6, 3.2, 4.0])
total = int(t + 4)
def tm(key):
    sec = int(marks[key]); return f"{sec//60:02d}:{sec%60:02d}" if sec < 3600 else f"{sec//3600}:{(sec%3600)//60:02d}:{sec%60:02d}"
I = lambda text, key: {"text": text, "time": tm(key)}

notes = {
  "title": "Lumio 秋季新品上市規劃會議",
  "summary": [
    I("桂花拿鐵試喝回饋 4.3 分，比夏季的檸檬冷萃高；糖漿改成前一天預調，出杯速度跟一般拿鐵差不多。", "score"),
    I("栗子燕麥拿鐵原本的燕麥奶十月缺貨，改用 Oatly 咖啡師版本，一杯成本多約 3 元。", "oatly"),
    I("上市日期從 10 月 1 日延到 10 月 15 日，讓 28 間門市分北區、中南部兩梯完成員工訓練。", "date"),
    I("Instagram 宣傳預算先抓 5 萬元，KOL 改找 1～5 萬粉絲的中小型帳號，互動率反而較高。", "budget"),
    I("PayLink 想在上市第一週做點數加倍，成本還要看上一季的兌換率；備案是第二杯半價券。", "double"),
    I("四間門市的 POS 在中午尖峰當機 3～5 分鐘，IT 懷疑跟外送平台的訂單同步有關，要在上市前解決。", "crash"),
  ],
  "decisions": [
    I("桂花拿鐵配方定案，糖漿改為前一天預調。", "recipe"),
    I("栗子燕麥拿鐵改用 Oatly 燕麥奶。", "useoatly"),
    I("上市日期從 10 月 1 日延到 10 月 15 日。", "date"),
    I("Instagram 宣傳預算先抓 5 萬元，KOL 以中小型帳號為主。", "budget"),
    I("試吃活動先在信義、中山兩間門市辦。", "tasting"),
  ],
  "actionItems": [
    {"owner": "陳志明", "task": "提出 Instagram 投放計畫和 KOL 名單，附各帳號近三個月的互動數據、預計拍攝的門市和時間", "due": "2026-10-03", "time": tm("budget")},
    {"owner": "張雅婷", "task": "確認 PayLink 點數加倍的成本，並準備第二杯半價券的備案", "due": "2026-09-29", "time": tm("costtask")},
    {"owner": "王建宏", "task": "請 IT 查出 POS 尖峰時段當機的原因，找不到就先準備備用 iPad", "due": "2026-10-08", "time": tm("postask")},
    {"owner": "王建宏", "task": "整理 POS 當機時的處理 SOP，排進新品訓練", "due": "", "time": tm("soptask")},
    {"owner": "王建宏", "task": "跟信義、中山店長確認試吃活動的班表", "due": "", "time": tm("shift")},
    {"owner": "林佳怡", "task": "更新上市時程表，通知各門市店長", "due": "", "time": tm("date")},
    {"owner": "林佳怡", "task": "跟財務確認試吃場地費由行銷還是門市出", "due": "下次會議前", "time": tm("feetask")},
  ],
  "openQuestions": [
    I("LINE 官方帳號要不要跟 PayLink 活動一起推？等點數成本出來再決定。", "linewait"),
    I("信義店門口試吃的商場場地費，由行銷還是門市出？", "fee"),
  ],
  "topics": [
    {"title": "秋季新品配方與上市日期", "start": tm("start"), "points": [I("桂花糖漿前一天預調、冷藏可放三天", "premix"), I("栗子拿鐵改用 Oatly，一杯多約 3 元", "cost3"), I("員工訓練分兩梯，上市延到 10/15", "twobatch")]},
    {"title": "Instagram 與 KOL 宣傳預算", "start": tm("t2"), "points": [I("預告期用 Reels 拍桂花糖漿的製作過程", "reels"), I("預算從 8 萬降到 5 萬，KOL 找中小型帳號", "50k"), I("KOL 到門市拍攝要先通知店長排人力", "kolstore")]},
    {"title": "PayLink 會員點數活動", "start": tm("t3"), "points": [I("上市第一週點數加倍，拉回三個月沒消費的會員", "double"), I("POS 要新增商品分類規則，10/10 前上線測試", "posrule"), I("備案：買新品送第二杯半價券", "backup")]},
    {"title": "門市 POS 點餐系統當機", "start": tm("t4"), "points": [I("信義店上週五中午當機兩次，有客人直接離開", "xinyi"), I("懷疑 Uber Eats、foodpanda 訂單同時進來時卡住", "cause"), I("找不到原因就先準備備用 iPad", "ipad")]},
    {"title": "試吃活動與門市人力", "start": tm("t5"), "points": [I("先在信義、中山兩間人流多的門市試辦", "xinyizs"), I("試吃時發小卡，請客人掃 QR code 加入 PayLink", "card"), I("商場場地費下次會議決定", "feetask")]},
  ],
  "people": [
    {"name": "林佳怡", "points": [I("主持會議，確認新品配方、上市日期和各項預算", "start"), I("把宣傳預算從 8 萬降到 5 萬，保留第四季的聖誕檔期", "50k"), I("要求 POS 當機一定要在上市前解決", "postask")]},
    {"name": "陳志明", "points": [I("提議用顧客提到的桂花香氣當廣告切入點", "aroma"), I("宣傳分預告期和上市後兩段，搭配 KOL 到店拍攝", "reels"), I("建議 LINE 官方帳號跟 PayLink 活動同一則訊息一起發", "lineview")]},
    {"name": "王建宏", "points": [I("反映桂花糖漿會拖慢出杯，建議前一天預調", "syrup"), I("28 間門市的訓練至少要兩週，建議延後上市", "training"), I("回報四間門市 POS 在尖峰時段當機", "crash")]},
    {"name": "張雅婷", "points": [I("燕麥奶缺貨，建議改用 Oatly 咖啡師版本", "oatly"), I("用夏季活動的數據說明中小型 KOL 互動率較高", "cpm"), I("規劃 PayLink 點數加倍，並準備第二杯半價的備案", "backup")]},
  ],
  "custom": [],
  "reviewItems": [
    {"time": tm("cost3"), "question": "栗子燕麥拿鐵改用 Oatly 後，一杯多的是「3 元」嗎？"},
    {"time": tm("feetask"), "question": "「跟財務確認場地費」的期限是下次會議前嗎？下次會議是哪一天？"},
  ],
}
fx = {"meetings": [{
  "key": "lumio",
  "meeting": {"title": "Lumio 秋季新品上市規劃會議", "titleLocked": True, "meetingDate": "2026-09-21",
              "participants": "林佳怡、陳志明、王建宏、張雅婷", "sourceFilename": "2026-09-21 秋季新品會議.m4a",
              "durationSeconds": total, "templateId": "general", "userNotes": "", "language": "zh",
              "folder": "Lumio 新品上市", "channels": "mic"},
  "segments": segs, "speakers": {str(k): v for k, v in SPK.items()}, "voices": {}, "bookmarks": [],
  "glossary": ["Lumio", "Oatly", "PayLink", "KOL", "Reels", "foodpanda", "Uber Eats"],
  "notes": notes, "answers": [], "history": [], "question": "", "knownPeople": list(SPK.values()),
}]}
json.dump(fx, open(sys.argv[1], "w"), ensure_ascii=False, indent=1)
print("segments", len(segs), "duration", total, "=", total//60, "min", total%60, "s")

# 資料夾截圖用的其他會議：只有幾句逐字稿和一兩句摘要（畫面上只看得到標題）
FILLERS = [
    ("Lumio 通路鋪貨進度確認", "2026-10-21", 1520, "Lumio 新品上市", {1: "林佳怡", 3: "王建宏"}, "北區 12 間門市已經到貨，中南部下週三前補齊。"),
    ("Lumio 發表會彩排檢討", "2026-10-28", 2280, "Lumio 新品上市", {1: "林佳怡", 2: "陳志明"}, "彩排時投影片切換太慢，正式場改用備用筆電。"),
    ("咖啡店老闆使用回饋訪談", "2026-10-16", 1860, "客戶訪談", {1: "林佳怡", 2: "Amy"}, "老闆希望 POS 能直接看到外送平台的訂單。"),
    ("外帶顧客需求訪談", "2026-10-09", 1310, "客戶訪談", {1: "張雅婷", 2: "受訪者"}, "外帶顧客最在意等待時間，希望可以先在 App 點餐。"),
    ("包裝設計第二輪評審", "2026-10-22", 2410, "設計評審", {1: "張雅婷", 2: "陳志明"}, "第二版杯套的桂花插畫保留，字體改成比較細的版本。"),
    ("杯套與提袋設計討論", "2026-10-15", 1690, "設計評審", {1: "張雅婷", 2: "王建宏"}, "提袋改成可以放兩杯的尺寸，門市回收率比較高。"),
    ("週一部門例會", "2026-11-03", 1750, "", {1: "林佳怡", 2: "陳志明", 3: "王建宏"}, "各組報告本週進度，聖誕檔期的提案下週一前交。"),
    ("新人到職說明", "2026-11-05", 1240, "", {1: "林佳怡"}, "介紹門市營運流程和 PayLink 會員制度。"),
    ("年度預算初步討論", "2026-11-10", 2690, "", {1: "林佳怡", 2: "張雅婷"}, "明年行銷預算先抓今年的 1.1 倍，數位廣告比例提高。"),
]
for n, (title, date, dur, folder, spk, line) in enumerate(FILLERS, 1):
    segs2 = [{"start": 2.0, "end": 9.0, "text": line, "lowConfidence": False, "speaker": 1},
             {"start": 10.0, "end": 16.0, "text": "好，那我們照這個方向進行。", "lowConfidence": False, "speaker": max(spk)}]
    fx["meetings"].append({
        "key": f"filler{n}",
        "meeting": {"title": title, "titleLocked": True, "meetingDate": date, "participants": "、".join(spk.values()),
                    "sourceFilename": f"{date} {title}.m4a", "durationSeconds": dur, "templateId": "general", "userNotes": "",
                    "language": "zh", "folder": folder, "channels": "mic"},
        "segments": segs2, "speakers": {str(k): v for k, v in spk.items()}, "voices": {}, "bookmarks": [], "glossary": [],
        "notes": {"title": title, "summary": [{"text": line, "time": "00:02"}], "decisions": [], "actionItems": [], "openQuestions": [],
                  "topics": [], "people": [], "custom": [], "reviewItems": []},
        "answers": [], "history": [], "question": "", "knownPeople": [],
    })
json.dump(fx, open(sys.argv[1], "w"), ensure_ascii=False, indent=1)
print("meetings", len(fx["meetings"]))
