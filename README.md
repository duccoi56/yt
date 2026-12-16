# YtMp3 – Webapp chuyển YouTube sang MP3 / OGG / M4A

Viết lại [PackJC/YoutubeToMP3](https://github.com/PackJC/YoutubeToMP3) (WinForms, chỉ chạy Windows)
thành webapp **ASP.NET Core 8** đa nền tảng: dán nhiều link, theo dõi tiến độ trực tiếp, tải từng file hoặc cả gói .zip,
có ảnh bìa và tên bài hát.

```
src/YtMp3.Core/          thư viện lõi: URL, tải audio, ffmpeg, gắn tag (không phụ thuộc UI)
src/YtMp3.Api/           Web API + hàng đợi + SSE + cache + giao diện web (wwwroot/)
src/YtMp3.Cli/           CLI `ytmp3` để chạy thử pipeline không cần web
tests/YtMp3.Core.Tests   unit test + test end-to-end với ffmpeg thật
tests/YtMp3.Api.Tests    test tích hợp API (YouTube giả, đồng hồ giả)
tests/Shared/            extractor giả + tiện ích tạo media dùng chung
```

## Yêu cầu
- .NET SDK 8
- `ffmpeg` có `libmp3lame` và `libopus` (Ubuntu: `apt install ffmpeg`, Windows: `winget install ffmpeg`, macOS: `brew install ffmpeg`)

## Chạy webapp
```bash
dotnet run --project src/YtMp3.Api
# mở http://localhost:5080
```
Bản chạy thật: `dotnet publish src/YtMp3.Api -c Release -o out`, rồi **chạy từ trong thư mục `out`**
(`cd out && dotnet YtMp3.Api.dll --urls http://0.0.0.0:8080`), vì giao diện web được đọc từ `out/wwwroot`.

Cấu hình trong `src/YtMp3.Api/appsettings.json` (mục `YtMp3`) hoặc biến môi trường, ví dụ `YtMp3__MaxUrlsPerJob=10`:

| Khoá | Mặc định | Ý nghĩa |
|---|---|---|
| `DataDirectory` | thư mục temp | Nơi chứa file tạm, cache, zip (xoá sạch khi khởi động) |
| `FfmpegPath` | `ffmpeg` | Đường dẫn ffmpeg |
| `Extractor` | `Auto` | `Auto`, `YtDlp` hoặc `YoutubeExplode` |
| `YtDlpPath` | `yt-dlp` | Đường dẫn yt-dlp |
| `CookiesFile` | (trống) | File cookies.txt của YouTube (chỉ với yt-dlp) |
| `Proxy` | (trống) | Proxy cho yt-dlp |
| `MaxConcurrentConversions` | 2 | Số video xử lý cùng lúc |
| `MaxUrlsPerJob` | 20 | Số link tối đa mỗi lần |
| `QueueCapacity` | 100 | Số video chờ tối đa (vượt → 503) |
| `MaxDurationMinutes` | 60 | Độ dài video tối đa (0 = không giới hạn) |
| `DefaultBitrate` | 192 | Bitrate mặc định |
| `JobTtlMinutes` | 60 | Job đã xong bị xoá sau thời gian này |
| `CacheTtlMinutes` | 180 | File đã chuyển đổi bị xoá nếu không ai dùng (≥ JobTtl) |
| `CleanupIntervalSeconds` | 300 | Chu kỳ dọn dẹp |
| `MaxCacheSizeMB` | 0 (Docker: 800) | Dung lượng cache tối đa, vượt thì xoá file ít dùng nhất (0 = không giới hạn) |

## Chạy bằng Docker / deploy lên mạng
```bash
docker build -t ytmp3 .
docker run -p 8080:8080 ytmp3        # http://localhost:8080
```
Image đã có sẵn ffmpeg, chạy bằng user thường, đọc cổng từ biến `PORT` (Render, Railway, Koyeb… tự đặt biến này).

**Render.com (làm được hoàn toàn trên điện thoại):** đăng nhập Render bằng GitHub → **New → Blueprint** → chọn repo này
(Render đọc `render.yaml`) → **Apply**. Sau vài phút sẽ có link dạng `https://ytmp3-xxxx.onrender.com`.
Gói miễn phí "ngủ" sau 15 phút không dùng, lần mở đầu tiên chờ ~1 phút.

> ⚠️ Máy chủ cloud (Render, Railway, VPS…) thường bị YouTube chặn bằng kiểm tra chống bot, khi đó mọi video báo
> "Video không khả dụng". Giao diện vẫn chạy, nhưng để chuyển đổi được thật, nên chạy trên máy tính ở nhà (xem dưới).

**Dùng từ điện thoại khi chạy trên máy tính ở nhà:** chạy `dotnet run --project src/YtMp3.Api --urls http://0.0.0.0:5080`
(hoặc `docker run -p 5080:8080 ytmp3`), rồi trên điện thoại cùng Wi-Fi mở `http://<IP-máy-tính>:5080`
(xem IP bằng `ipconfig` trên Windows; có thể phải cho phép cổng 5080 trong Windows Firewall).

## yt-dlp, cookie và proxy (khi YouTube chặn máy chủ)
App có hai bộ tải YouTube: **yt-dlp** (mặc định trong Docker image, kèm Deno) và **YoutubeExplode** (dự phòng).
`Extractor = Auto` dùng yt-dlp nếu tìm thấy trên máy, nếu không thì dùng YoutubeExplode. Xem bộ đang dùng tại `/api/health`.

Nếu video báo **"YouTube đang chặn máy chủ này"**, có thể thêm cookie của một tài khoản YouTube:

1. **Lấy cookies.txt** (cần máy tính, làm một lần). Nên dùng một tài khoản Google phụ, vì tài khoản dùng cho việc này có thể bị YouTube hạn chế:
   - Mở cửa sổ ẩn danh, đăng nhập YouTube.
   - Trong cùng cửa sổ, mở tab `https://www.youtube.com/robots.txt`.
   - Dùng tiện ích **"Get cookies.txt LOCALLY"** (Chrome/Firefox) để xuất cookie của `youtube.com` (định dạng Netscape).
   - Đóng cửa sổ ẩn danh ngay (không đăng xuất), để cookie không bị YouTube đổi.
2. **Đưa lên Render**: vào service → **Environment** →
   - **Secret Files → Add Secret File**: tên `cookies.txt`, dán nội dung file.
   - **Environment Variables → Add**: `YtMp3__CookiesFile` = `/etc/secrets/cookies.txt`.
   - Lưu → Render tự deploy lại. Mở `/api/health` phải thấy `"cookies": true`.
3. Cookie hết hạn sau một thời gian; khi lại bị chặn, xuất cookie mới và thay nội dung secret file.

Proxy (ví dụ proxy dân dụng trả phí): biến môi trường `YtMp3__Proxy` = `http://user:pass@host:port`.
Khi YouTube thay đổi và yt-dlp ngừng chạy: trên Render bấm **Manual Deploy → Clear build cache & deploy** để lấy bản yt-dlp mới nhất.

## Web API
| Method | Đường dẫn | Mô tả |
|---|---|---|
| GET | `/api/health` | Phiên bản ffmpeg, số job/hàng đợi/cache |
| GET | `/api/config` | Định dạng, bitrate, giới hạn (cho giao diện) |
| GET | `/api/info?url=` | Xem trước: tiêu đề, kênh, thời lượng, thumbnail |
| POST | `/api/jobs` | `{"urls":[…], "format":"mp3\|ogg\|m4a", "bitrate":192, "embedCover":true}` → 202 + job |
| GET | `/api/jobs/{id}` | Trạng thái job và từng video |
| GET | `/api/jobs/{id}/events` | **SSE**: sự kiện `job` (snapshot) mỗi khi thay đổi, `done` khi xong |
| POST | `/api/jobs/{id}/cancel` | Huỷ job (dừng cả ffmpeg đang chạy) |
| GET | `/api/jobs/{id}/file` | 1 file → tải trực tiếp; nhiều file → `.zip` |
| GET | `/api/jobs/{id}/items/{index}/file` | Tải một file trong job |

Lỗi trả về dạng RFC 7807 kèm `code` (`InvalidUrl`, `VideoUnavailable`, `VideoTooLong`, `TooManyUrls`, `QueueFull`, `JobNotFound`, …);
giao diện dịch `code` sang tiếng Việt.

**Cách hoạt động:** mỗi video trong job được đưa vào hàng đợi; N worker lấy ra xử lý. Kết quả được **cache** theo
(video, định dạng, bitrate, ảnh bìa): cùng video + cùng tuỳ chọn chỉ chuyển đổi một lần, kể cả khi hai người yêu cầu
cùng lúc (dùng chung một lần chuyển đổi và tiến độ). Huỷ job chỉ dừng chuyển đổi khi không còn ai khác chờ nó.
File zip được tạo khi tải lần đầu (không nén lại, vì audio đã nén sẵn).

## Chạy CLI và test
```bash
dotnet run --project src/YtMp3.Cli -- check                          # kiểm tra ffmpeg
dotnet run --project src/YtMp3.Cli -- info https://youtu.be/<id>     # xem thông tin
dotnet run --project src/YtMp3.Cli -- https://youtu.be/<id> -f mp3 -b 320 -o ./music
dotnet test
```
Tuỳ chọn CLI: `-f mp3|ogg|m4a`, `-b 64..320`, `-o <thư mục>`, `--max-minutes <n>` (0 = không giới hạn),
`--no-tags`, `--no-cover`, `--no-copy`, `--ffmpeg <đường dẫn>`. Mã thoát: 0 OK, 1 có link lỗi, 2 sai tham số, 130 bị huỷ.

## Pipeline
```
URL ─► YoutubeUrl.ParseVideoId ─► extractor.GetMetadata ─► kiểm tra độ dài/livestream
    ─► extractor.DownloadAudio (chỉ luồng audio) ─► ffmpeg (encode hoặc copy) ─► TagLib (tag + ảnh bìa)
    ─► đặt tên an toàn ─► thư mục output        (thư mục tạm luôn được xoá, kể cả khi lỗi/huỷ)
```
Tiến độ báo qua `IProgress<ConversionProgress>` (stage + % tổng), giai đoạn 1 sẽ đẩy thẳng ra SSE.

| Thành phần | Vai trò |
|---|---|
| `YoutubeUrl` | Tách video id; host phải khớp **chính xác** danh sách cho phép |
| `IYoutubeExtractor` / `YoutubeExplodeExtractor` | Lấy metadata, tải audio, thumbnail. Có thể thay bằng yt-dlp |
| `FfmpegConverter` | Gọi ffmpeg qua `ArgumentList`, đọc tiến độ `-progress`, huỷ = kill process |
| `AudioTagger` | Title, artist (kênh), năm, URL nguồn, ảnh bìa (ID3v2.3 / Vorbis / MP4) |
| `FileNameSanitizer` | Tên file an toàn cho Windows/Linux, giữ tiếng Việt (NFC), tránh trùng tên |
| `ConversionPipeline` | Ghép các bước trên, ném `YtMp3Exception` với `ErrorCode` để API map ra HTTP |

## Thay đổi so với repo gốc
| Repo gốc | Giai đoạn 0 |
|---|---|
| Tải luồng **video** chất lượng cao nhất rồi tách tiếng | Chỉ tải luồng **audio-only**, ưu tiên codec copy được |
| MediaToolkit (ffmpeg cũ, chỉ Windows, không progress/huỷ) | ffmpeg hệ thống, có progress + huỷ |
| `host.Contains("youtube.com")` (chấp nhận `youtube.com.evil.com`) | So khớp host chính xác + kiểm tra định dạng id |
| `.aac` thô (không chứa được tag) | `.m4a` (AAC trong MP4, có tag + ảnh bìa) |
| OGG luôn encode lại | Copy Opus gốc của YouTube → nhanh, không giảm chất lượng |
| TagLibSharp khai báo nhưng không dùng, checkbox thumbnail chưa làm | Tag + ảnh bìa (WebP/BMP tự đổi sang JPEG) |
| MessageBox/SaveFileDialog trong logic tải | Lõi không có UI, lỗi có mã `ErrorCode` |
| File tạm còn lại khi lỗi | Thư mục tạm riêng mỗi job, luôn xoá |
| Không có test | 145 test (lõi + API) |

## Lộ trình
- [x] Giai đoạn 0 – thư viện lõi + CLI
- [x] Giai đoạn 1 – Web API, hàng đợi, SSE, giao diện web
- [x] Giai đoạn 2 – nhiều link + zip, OGG/M4A, bitrate, ảnh bìa, cache
- [ ] Giai đoạn 3 – rate limit theo IP, giới hạn dung lượng đĩa, chia lượt công bằng giữa người dùng, logging (Docker: đã có)
- [x] `YtDlpExtractor` + cookie + proxy
- [ ] Mở rộng – playlist, tài khoản

## Lưu ý: YouTube chặn IP máy chủ
Trên IP cloud/VPS, YouTube thường trả `LOGIN_REQUIRED – "Sign in to confirm you're not a bot"`
và YoutubeExplode báo thành `VideoUnavailable`. Trên máy cá nhân (IP dân dụng) thường không bị.
Cách xử lý: dùng yt-dlp (mặc định trong Docker), thêm cookie hoặc proxy (xem mục trên), hoặc chạy trên máy/IP dân dụng.

## Pháp lý
Chỉ dùng cho nội dung bạn có quyền tải (video của bạn, Creative Commons...). Điều khoản YouTube cấm tải
nội dung khi không được phép. Mã nguồn này viết mới, không sao chép code GPLv3 của repo gốc.
