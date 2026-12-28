# API بازی برای کلاینت Unity

کلاینت آماده است: `unity/server-link` (`Core/Api.cs`، `Game/Link.cs`، `Game/MenuServer.cs`).

- سرآیند همه‌ی `/v1/me`: `Authorization: Bearer <token>`؛ همان توکن پیام `hello`.
- هر `POST` و `PUT` روی دارایی: `Idempotency-Key` یکتا برای هر لمس دکمه. اگر پاسخ نرسید، با **همان** کلید دوباره بفرست؛ یک بار حساب می‌شود.
- پاسخ تغییرها: `{ "result": ..., "me": ... }`. `me` همه‌ی دارایی بازیکن بعد از کار است؛ همان را نشان بده.
- خطا: `{ "error": { "code", "message" } }`. `message` فارسی و آماده‌ی نمایش است.

## شروع بازی

| مسیر | کار |
|---|---|
| `GET /v1/app/status?store=&versionCode=` | تعمیر و آپدیت، پیش از ورود |
| `GET /v1/me/start?store=&version=&source=&device=` | رویداد، `closedCards` (کارت‌هایی که فعلاً در نبرد پذیرفته نمی‌شوند)، تبلیغ، آزمایش، محصول‌ها، تعداد پیام، نسخه‌ی عددها |
| `GET /v1/me` | دارایی، کارت‌ها، صندوق‌ها، مأموریت‌ها، راه‌ها |
| `GET /v1/rules/economy` و `/v1/rules/cards` | عددهای منتشرشده؛ فقط وقتی نسخه فرق کرده |

## دارایی

| مسیر | کار |
|---|---|
| `POST /v1/me/cards/{card}/upgrade`، `armor`، `power`، `evolve`، `mastery` | کارت |
| `POST /v1/me/chests/{0-3}/start`، `open`، `speed` | صندوق؛ `speed` با گوهر |
| `POST /v1/me/shop/{chest,gold,steel,deal}/{index}` | خرید با پول بازی |
| `POST /v1/me/claim/{gift,quest,pass,ad}` و `/mission/{i}`، `/road/{i}` | گرفتن جایزه |
| `PUT /v1/me/decks/{0-4}` با `{ cards, tower }` | دسته |
| `POST /v1/me/solo` با `{ cards, mode }` | شروع نبرد با رایانه. `mode`: خالی، `two`، `league` یا شناسه‌ی چالش (`x3`، `cup`، `draft`، ...). `setup` را در `BattleConfig` بگذار |
| `POST /v1/me/solo/{id}` با `{ moves, winner, gaveUp, picks }` | پایان. `moves` همان `Battle.log` است و سرور دوباره بازی می‌کند. `gaveUp` تیک تسلیم است. `picks` فقط برای نبرد گزینشی: چهار عدد ۰ یا ۱ |

- لیگ یا چالشی که شروع شود و نتیجه‌اش نیاید، با شروع نبرد بعدی باخت حساب می‌شود.
- نبرد معمولی با رایانه فقط زیر `battle.soloTrophyLimit` (پیش‌فرض ۱۰۰۰) جام را عوض می‌کند.
- قدرت‌گشایی گوهر می‌خواهد و هر پله یک خوان رستم.

## نبرد آنلاین

همان WebSocket قبلی. در `hello` این‌ها را هم بفرست: `store`، `version`، `cards` (نسخه‌ی کارتی که گرفته‌ای، صفر یعنی داخل APK). در `match`، `cards` می‌گوید نبرد با کدام جدول است؛ `Battle` را با همان بساز. پیام `{ "t": "inbox" }` یعنی پیام تازه آمده.

`device` (مدل گوشی) را هم در `hello` بفرست تا ناهماهنگی نبرد به تفکیک گوشی دیده شود.

### چند سرور نبرد

- در `join`، `createRoom` و `joinRoom` مقدار `"moves": 1` یعنی گوشی جابه‌جایی را بلد است. گوشی بدون آن فقط روی همان سرور حریف پیدا می‌کند.
- `{ "t": "move", "node": "n2", "ticket": "..." }`: اتصال را ببند، به `<نشانی>/n2` وصل شو، `hello` بفرست و همان درخواست را با `"ticket"` تکرار کن. اگر `ticket` خالی بود، بدون آن.
- بعد از قطع اتصال همیشه از نشانی اصلی شروع کن، نه از سرور قبلی.

## بقیه

| مسیر | کار |
|---|---|
| `POST /v1/me/purchases` با `{ store, sku, token }` | رسید خرید. تا `pending` است دوباره بفرست؛ بعد از `granted` خرید را در فروشگاه مصرف کن. هنگام خرید، `developerPayload` را کد بازیکن بگذار |
| `GET /v1/me/inbox`، `POST .../{id}/open`، `click`، `claim` | صندوق پیام؛ `banner` شناسه‌ی بنری است که باید نشان دهی |
| `GET, POST /v1/me/tickets` با `{ topic, subject, text, purchase }`، `POST .../{id}` با `{ value }` | پشتیبانی |
| `POST /v1/me/reports` با `{ target, kind, text, message, match }` | گزارش. `kind`: `chat`، `name`، `cheat`، `other`. `message` همان `id` پیام قبیله و `target` همان `pid` است |
| `POST /v1/me/events/{id}/{goal}` | جایزه‌ی رویداد |
| `POST /v1/me/ads` با `[{ place, network, views, clicks, empty }]` | شمارش تبلیغ، هر چند دقیقه یک بار |
| `GET /v1/news` | خبرهای سایت؛ بدون ورود |
| `POST /v1/recover` با `{ value }` | کد بازیابی؛ توکن تازه می‌دهد |
| `POST /v1/me/erase` با `{ confirm: "<کد بازیکن>" }` | حذف حساب |
