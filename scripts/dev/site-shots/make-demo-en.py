# 英文官網用的示範會議（docs/website.md §16.5）：跟中文那場同一場會議的英文版，python3 make-demo-en.py <輸出.json>
import json, sys, random

SPK = {1: "Emma Lin", 2: "Daniel Chen", 3: "Kevin Wang", 4: "Grace Chang"}
L = []
def say(s, text, mark=None): L.append((s, text, mark))

say(1, "Okay, let's get started. Today we need to lock the launch schedule for the fall drinks, and check the marketing budget and store readiness.", "start")
say(1, "Product first. You've all seen last week's tasting feedback for the Osmanthus Latte. It scored 4.3 overall, higher than the summer Lemon Cold Brew.", "score")
say(2, "Right. The thing people mentioned most was the aroma. A lot of them said it smells like the osmanthus cakes they had as kids. That's a great angle for the ads.", "aroma")
say(3, "One concern from the stores, though. With the current ratio, each cup needs two extra pumps of osmanthus syrup, and that slows us down at peak hours.", "syrup")
say(1, "Can we pre-mix the syrup? Like we do with caramel, make a batch the night before.")
say(3, "Yes, I checked with R&D. Pre-mixed and refrigerated, it keeps for three days without losing flavor. Then it's about as fast as a regular latte.", "premix")
say(1, "Great, then the Osmanthus Latte recipe is final. What about the chestnut one?", "recipe")
say(4, "For the Chestnut Oat Latte, our supplier says the oat milk we use will be out of stock in October. They suggest switching to Oatly Barista Edition.", "oatly")
say(2, "Oatly is a good fit. The brand has a loyal following, so we can tag them on Instagram and maybe even do a collab post.", "collab")
say(1, "How much more does it cost?")
say(4, "About three dollars more per cup. If we keep the price, the margin drops a little, but it's still within our range.", "cost3")
say(1, "Okay, let's switch to Oatly. Next, the launch date. We planned October 1st. Kevin, can the stores make it?", "useoatly")
say(3, "Honestly, it's tight. We need staff training for the new drinks, and scheduling 28 stores takes at least two weeks. It's already September 21st.", "training")
say(1, "What if we move it to October 15th?")
say(3, "The 15th works. We can train in two rounds, north first, then central and south.", "twobatch")
say(2, "Two more weeks helps marketing too. We get extra time to build up teasers on social media.", "warmup")
say(1, "Okay, the launch moves from October 1st to October 15th. I'll update the timeline and let the store managers know.", "date")
say(1, "Now promotion. Daniel, what's the plan for Instagram?", "t2")
say(2, "We're thinking two phases. First, a teaser period from October 1st to 14th, with Reels showing the osmanthus going from harvest to syrup. More of a brand story.", "reels")
say(2, "Second, the two weeks after launch, focused on the in-store experience. We bring influencers into stores for unboxing videos, plus a giveaway in Stories.", "kolvisit")
say(1, "What's the budget?")
say(2, "Ads plus influencers, around eighty thousand. Thirty for ads, fifty for influencer partnerships.", "80k")
say(1, "Eighty is a lot. We still have the Christmas campaign in Q4. I'd like to keep this fall push to fifty thousand.", "50k")
say(2, "With fifty, we can only work with small and mid-size accounts, around ten to fifty thousand followers.")
say(4, "Smaller accounts aren't necessarily worse. In the summer campaign, accounts with around twenty thousand followers had the best engagement, and the CPM was lower too.", "cpm")
say(2, "That's true. Then let's focus on mid-size accounts and pick five or six that fit coffee and lifestyle.", "pick")
say(1, "Okay, the Instagram budget is fifty thousand, mostly mid-size influencers. Daniel, can you send me the ad plan and influencer list by October 3rd?", "budget")
say(2, "Sure, by the 3rd. I'll include each account's engagement over the past three months.", "kollist")
say(3, "One more thing. When influencers film in a store, can you tell us which store first? Managers need to plan staffing, or it's hard to accommodate filming at peak hours.", "kolstore")
say(2, "No problem. Once the list is final, I'll include the stores and times we plan to visit.")
say(1, "Good. Should we push this on our LINE official account too?", "line")
say(2, "LINE makes sense, but it depends on the PayLink promotion. Ideally it all goes out in one message, or members get spammed.", "lineview")
say(1, "Okay, let's discuss that with PayLink in a minute.")
say(1, "Grace, what about PayLink?", "t3")
say(4, "We'd like to double points in launch week. Members who buy the new drinks get double points, to win back members who haven't bought anything in three months.", "double")
say(1, "Do we know the cost?")
say(4, "Still working on it. Doubling points isn't expensive by itself, but it depends on how many people redeem. I need last quarter's redemption rate from finance to estimate properly.", "redeem")
say(3, "The store POS has to recognize the new drinks to give double points, right? Does the system need changes?")
say(4, "Yes, but it's just a new product category rule. IT says about two days, so we can start testing before October 10th.", "posrule")
say(1, "Okay. Grace, please confirm the cost of double points and report back next Tuesday, then we'll decide.", "costtask")
say(4, "Okay, by next Tuesday. If it's too expensive, I'll prepare a backup, like a buy-one-get-the-second-half-price coupon with the new drinks.", "backup")
say(2, "The half-price coupon is easy to promote too. On Instagram it's simpler to explain than double points.", "halfprice")
say(1, "Prepare both. And whether LINE goes out together, we'll decide once Grace has the numbers.", "linewait")
say(4, "Agreed. If we send a message and then change the promotion, members will get confused.")
say(1, "Kevin, you mentioned the POS. Have stores been reporting problems with the ordering system?", "t4")
say(3, "Yes. Four stores reported it in the past two weeks. The POS freezes at the lunch rush for three to five minutes before it recovers.", "crash")
say(3, "Xinyi was the worst. It froze twice last Friday at lunch, almost twenty people were waiting, and some customers just left.", "xinyi")
say(1, "Do we know why?")
say(3, "Not yet. IT suspects it's Uber Eats and foodpanda orders arriving at the same time and the sync getting stuck, but that's not confirmed.", "cause")
say(4, "If it's the delivery orders, launch week will bring even more orders, and it could get worse.", "worse")
say(1, "This has to be fixed before launch. Kevin, can you get IT to find the cause by October 8th?", "postask")
say(3, "Yes, I'll set up a meeting with IT today. If there's still no answer by the 8th, we'll get backup iPads ready so stores can at least take orders by hand.", "ipad")
say(1, "Good, we need a backup plan. And for store managers, is there an SOP for when it freezes?", "sop")
say(3, "There's no formal SOP, each store handles it on its own. I'll write one and include it in the new drink training.", "soptask")
say(1, "Last item, the tasting event. The idea was tastings outside every store during launch week. Thoughts?", "t5")
say(3, "All 28 stores would stretch our staff. I'd start with the two busiest stores and expand if it works.", "twostores")
say(2, "Xinyi and Zhongshan are good picks. Weekday traffic is steady, and there are lots of tourists on weekends.", "xinyizs")
say(1, "Okay, the tasting starts at Xinyi and Zhongshan. Kevin, can you handle staffing?", "tasting")
say(3, "Yes. I'll confirm shifts with both store managers and add at least one person per shift for the tasting.", "shift")
say(4, "During the tasting we can ask customers to scan a QR code and join PayLink. That would boost membership too.", "qrcode")
say(2, "Right, we can make a small card. New drinks on one side, the PayLink QR code on the other.", "card")
say(1, "Nice, let's do that. What about the space? The entrance at Xinyi is the mall's public area. Do we need to rent it?", "venue")
say(3, "Yes, we have to apply with the mall, and there may be a venue fee. The question is whether marketing or the stores pay for it.", "fee")
say(1, "I'll check with finance, and we'll decide at the next meeting.", "feetask")
say(1, "Okay, that's about it for today. To recap: the Osmanthus Latte recipe is final, the chestnut latte switches to Oatly, launch moves to October 15th, the Instagram budget is fifty thousand, and the tasting starts at Xinyi and Zhongshan. I'll put everyone's action items in the notes. Thanks, everyone.", "wrap")

segs = []; t = 3.0; marks = {}
random.seed(7)
for s, text, mark in L:
    dur = round(len(text.split()) / 2.0 + 0.8, 1)
    start = round(t, 1); end = round(t + dur, 1)
    segs.append({"start": start, "end": end, "text": text, "lowConfidence": False, "speaker": s})
    if mark: marks[mark] = start
    t = end + random.choice([1.2, 1.6, 2.0, 2.6, 3.2, 4.0])
total = int(t + 4)
def tm(key):
    sec = int(marks[key]); return f"{sec//60:02d}:{sec%60:02d}"
I = lambda text, key: {"text": text, "time": tm(key)}
notes = {
  "title": "Lumio Fall Launch Planning",
  "summary": [
    I("The Osmanthus Latte scored 4.3 in tasting, beating the summer Lemon Cold Brew; syrup will be pre-mixed the night before so it's as fast as a regular latte.", "score"),
    I("The Chestnut Oat Latte switches to Oatly Barista Edition because the current oat milk is out of stock in October; about $3 more per cup.", "oatly"),
    I("Launch moves from October 1 to October 15 so all 28 stores can finish training in two rounds.", "date"),
    I("The Instagram budget is $50,000, focused on influencers with 10,000–50,000 followers, who had the best engagement.", "budget"),
    I("PayLink wants double points in launch week; the cost depends on last quarter's redemption rate, with a half-price coupon as the backup.", "double"),
    I("Four stores' POS froze for 3–5 minutes at lunch; IT suspects delivery-platform order sync, and it must be fixed before launch.", "crash"),
  ],
  "decisions": [
    I("Osmanthus Latte recipe is final; syrup is pre-mixed the night before.", "recipe"),
    I("Chestnut Oat Latte switches to Oatly.", "useoatly"),
    I("Launch moves from October 1 to October 15.", "date"),
    I("Instagram budget is $50,000, mostly mid-size influencers.", "budget"),
    I("The tasting event starts at the Xinyi and Zhongshan stores.", "tasting"),
  ],
  "actionItems": [
    {"owner": "Daniel Chen", "task": "Send the Instagram ad plan and influencer list, with each account's engagement and planned store visits", "due": "2026-10-03", "time": tm("budget")},
    {"owner": "Grace Chang", "task": "Confirm the cost of double PayLink points and prepare the half-price coupon backup", "due": "2026-09-29", "time": tm("costtask")},
    {"owner": "Kevin Wang", "task": "Have IT find the cause of the POS freezes; get backup iPads ready if needed", "due": "2026-10-08", "time": tm("postask")},
    {"owner": "Kevin Wang", "task": "Write an SOP for POS freezes and add it to the new drink training", "due": "", "time": tm("soptask")},
    {"owner": "Kevin Wang", "task": "Confirm tasting-event shifts with the Xinyi and Zhongshan managers", "due": "", "time": tm("shift")},
    {"owner": "Emma Lin", "task": "Update the launch timeline and notify store managers", "due": "", "time": tm("date")},
    {"owner": "Emma Lin", "task": "Check with finance whether marketing or the stores pay the venue fee", "due": "Before the next meeting", "time": tm("feetask")},
  ],
  "openQuestions": [
    I("Should the LINE official account go out together with the PayLink promotion? Decide after the cost is known.", "linewait"),
    I("Who pays the mall's venue fee for the Xinyi tasting, marketing or the stores?", "fee"),
  ],
  "topics": [
    {"title": "Fall drinks and launch date", "start": tm("start"), "points": [I("Pre-mix osmanthus syrup; keeps three days refrigerated", "premix"), I("Chestnut latte switches to Oatly, about $3 more per cup", "cost3"), I("Training in two rounds; launch moves to 10/15", "twobatch")]},
    {"title": "Instagram and influencer budget", "start": tm("t2"), "points": [I("Teaser Reels show how the syrup is made", "reels"), I("Budget cut from 80K to 50K; mid-size influencers", "50k"), I("Tell store managers before influencers film", "kolstore")]},
    {"title": "PayLink points promotion", "start": tm("t3"), "points": [I("Double points in launch week to win back lapsed members", "double"), I("New POS category rule, testing before 10/10", "posrule"), I("Backup: second drink half price", "backup")]},
    {"title": "Store POS freezes", "start": tm("t4"), "points": [I("Xinyi froze twice last Friday; customers left", "xinyi"), I("Suspected sync issue with Uber Eats and foodpanda orders", "cause"), I("Backup iPads if the cause isn't found", "ipad")]},
    {"title": "Tasting event and staffing", "start": tm("t5"), "points": [I("Start at the two busiest stores, Xinyi and Zhongshan", "xinyizs"), I("Hand out cards with a PayLink QR code", "card"), I("Venue fee decided at the next meeting", "feetask")]},
  ],
  "people": [
    {"name": "Emma Lin", "points": [I("Ran the meeting and confirmed recipes, launch date and budgets", "start"), I("Cut the promotion budget from 80K to 50K to save room for Christmas", "50k"), I("Asked for the POS freezes to be fixed before launch", "postask")]},
    {"name": "Daniel Chen", "points": [I("Suggested the osmanthus aroma as the ad angle", "aroma"), I("Proposed a teaser phase and in-store influencer visits", "reels"), I("Suggested sending LINE and PayLink in one message", "lineview")]},
    {"name": "Kevin Wang", "points": [I("Raised that the syrup slows down service; suggested pre-mixing", "syrup"), I("Said training 28 stores takes at least two weeks", "training"), I("Reported POS freezes at four stores", "crash")]},
    {"name": "Grace Chang", "points": [I("Suggested Oatly because the oat milk is out of stock", "oatly"), I("Showed mid-size influencers had better engagement", "cpm"), I("Planned double points with a half-price backup", "backup")]},
  ],
  "custom": [],
  "reviewItems": [
    {"time": tm("cost3"), "question": "Is the extra cost for Oatly “$3” per cup?"},
    {"time": tm("feetask"), "question": "Is the venue-fee follow-up due before the next meeting? When is it?"},
  ],
}
fx = {"meetings": [{
  "key": "lumio",
  "meeting": {"title": "Lumio Fall Launch Planning", "titleLocked": True, "meetingDate": "2026-09-21",
              "participants": "Emma Lin, Daniel Chen, Kevin Wang, Grace Chang", "sourceFilename": "2026-09-21 Fall launch.m4a",
              "durationSeconds": total, "templateId": "general", "userNotes": "", "language": "en",
              "folder": "Lumio launch", "channels": "mic"},
  "segments": segs, "speakers": {str(k): v for k, v in SPK.items()}, "voices": {}, "bookmarks": [],
  "glossary": ["Lumio", "Oatly", "PayLink", "Reels", "foodpanda", "Uber Eats"],
  "notes": notes, "answers": [], "history": [], "question": "", "knownPeople": list(SPK.values()),
}]}
FILLERS = [
    ("Lumio store rollout check-in", "2026-10-21", 1520, "Lumio launch", {1: "Emma Lin", 3: "Kevin Wang"}, "All 12 northern stores have stock; central and south by next Wednesday."),
    ("Lumio launch event rehearsal review", "2026-10-28", 2280, "Lumio launch", {1: "Emma Lin", 2: "Daniel Chen"}, "Slides switched too slowly in rehearsal; use the backup laptop on the day."),
    ("Café owner feedback interview", "2026-10-16", 1860, "Customer interviews", {1: "Emma Lin", 2: "Amy"}, "The owner wants delivery orders to show up directly on the POS."),
    ("Takeaway customer needs interview", "2026-10-09", 1310, "Customer interviews", {1: "Grace Chang", 2: "Guest"}, "Takeaway customers care most about waiting time and want to order ahead in the app."),
    ("Packaging design review, round 2", "2026-10-22", 2410, "Design reviews", {1: "Grace Chang", 2: "Daniel Chen"}, "Keep the osmanthus illustration on the sleeve; switch to the lighter font."),
    ("Cup sleeve and bag design", "2026-10-15", 1690, "Design reviews", {1: "Grace Chang", 2: "Kevin Wang"}, "Make the bag fit two cups; stores get more of them back."),
    ("Monday team sync", "2026-11-03", 1750, "", {1: "Emma Lin", 2: "Daniel Chen", 3: "Kevin Wang"}, "Weekly updates; the Christmas proposal is due next Monday."),
    ("New hire onboarding", "2026-11-05", 1240, "", {1: "Emma Lin"}, "Walked through store operations and the PayLink membership program."),
    ("Annual budget first pass", "2026-11-10", 2690, "", {1: "Emma Lin", 2: "Grace Chang"}, "Next year's marketing budget starts at 1.1× this year, with more digital ads."),
]
for n, (title, date, dur, folder, spk, line) in enumerate(FILLERS, 1):
    segs2 = [{"start": 2.0, "end": 9.0, "text": line, "lowConfidence": False, "speaker": 1},
             {"start": 10.0, "end": 16.0, "text": "Okay, let's go with that.", "lowConfidence": False, "speaker": max(spk)}]
    fx["meetings"].append({"key": f"filler{n}",
        "meeting": {"title": title, "titleLocked": True, "meetingDate": date, "participants": ", ".join(spk.values()),
                    "sourceFilename": f"{date} {title}.m4a", "durationSeconds": dur, "templateId": "general", "userNotes": "",
                    "language": "en", "folder": folder, "channels": "mic"},
        "segments": segs2, "speakers": {str(k): v for k, v in spk.items()}, "voices": {}, "bookmarks": [], "glossary": [],
        "notes": {"title": title, "summary": [{"text": line, "time": "00:02"}], "decisions": [], "actionItems": [], "openQuestions": [],
                  "topics": [], "people": [], "custom": [], "reviewItems": []},
        "answers": [], "history": [], "question": "", "knownPeople": []})
json.dump(fx, open(sys.argv[1], "w"), ensure_ascii=False, indent=1)
print("segments", len(segs), "duration", total, total//60, "min", "meetings", len(fx["meetings"]))
