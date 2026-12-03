# Kế hoạch: cửa sổ theo dõi task Claude Code

Trạng thái: **đã xong, đã chạy thử end-to-end** (nhánh `feat/task-monitor`). Ngày khảo sát: 2026-12-02. Spike bước 1
xong, kết quả ở mục "Kết quả spike".

## Mục tiêu

ClaudeUsageTray có thêm một cửa sổ nhỏ luôn ở trên cùng, đặt ở góc màn hình, liệt kê những việc đang chạy trong các
phiên Claude Code **đang mở**:

- phiên (thư mục làm việc, tiêu đề phiên nếu có);
- subagent đang chạy (mô tả, loại, model, thời gian đã chạy);
- lệnh shell chạy nền (`run_in_background`), workflow, monitor.

Việc xong thì ẩn ngay. Phiên đóng thì bỏ cả phiên.

## Quyết định đã chốt với user

| Câu hỏi | Chốt |
|---|---|
| Hiển thị ở đâu | Cửa sổ nhỏ topmost ở góc màn hình |
| Phạm vi | Chỉ phiên đang mở, gồm cả task chạy nền |
| Task xong | Ẩn ngay |
| Cài hook | Tự động: bật cửa sổ theo dõi thì cài hook, tắt thì gỡ |

## Đánh giá khả thi: KHẢ THI

Nguồn: tài liệu hook chính thức <https://code.claude.com/docs/en/hooks>, cộng với kiểm thực tế trên transcript `.jsonl`
của máy này.

| Cần biết | Cách lấy | Độ tin cậy |
|---|---|---|
| Phiên mở | Hook `SessionStart` (`session_id`, `cwd`, `transcript_path`, `session_title`) | Tài liệu |
| Phiên đóng | Hook `SessionEnd` (`reason`); dự phòng: xem ở mục Giới hạn | Tài liệu |
| Subagent bắt đầu | `SubagentStart` (`agent_id`, `agent_type`); mô tả, prompt, model lấy từ `PostToolUse` của tool `Agent` (`tool_response.status = "async_launched"`, có `agentId`, `description`, `resolvedModel`, `outputFile`) | Tài liệu |
| Subagent kết thúc | `SubagentStop` cùng `agent_id` | Tài liệu (chưa ghi rõ khi bị kill) |
| Lệnh shell nền bắt đầu | `PostToolUse` của `Bash`/`PowerShell` có `tool_input.run_in_background = true`; `tool_response` chứa chuỗi `Command running in background with ID: <id>. Output is being written to: <path>` | Thực tế (tài liệu không mô tả) |
| Task nền kết thúc (shell, agent nền, workflow, bị kill) | Theo dõi đuôi file `transcript_path`: khi task xong, Claude Code ghi một dòng `queue-operation` / `enqueue` chứa `<task-notification>` với `<task-id>` và `<status>` (`completed`, `failed`, `killed`) | Thực tế (định dạng nội bộ) |
| Đối chiếu định kỳ | `Stop` và `SubagentStop` gửi kèm `background_tasks[]` (`id`, `type`, `status`, `description`, `command`/`agent_type`): danh sách đầy đủ task nền tại thời điểm đó | Tài liệu |

Tài liệu không có hook nào báo khi một lệnh shell chạy nền kết thúc. Theo một feature request bên thứ ba, thông báo hoàn
tất được chèn thẳng vào hội thoại, không đi qua hook. Vì vậy kế hoạch kết hợp hai nguồn:

1. hook báo **bắt đầu**;
2. đọc transcript báo **kết thúc**, cộng với `background_tasks` để tự sửa sai.

## Kiểu hook: `http`

Claude Code hỗ trợ hook `type: "http"`: POST JSON đầu vào của hook tới `url`. Theo tài liệu, URL không kết nối được hoặc
trả mã khác 2xx là "non-blocking error". Tray tắt thì Claude Code vẫn chạy bình thường, và không cần `curl` hay khởi
động tiến trình mỗi lần gọi tool. Đặt `timeout` ngắn (vd 2 giây) và không đặt `onFailure`.

Mẫu ghi vào `~/.claude/settings.json` (port lấy từ config):

```json
{
  "hooks": {
    "SessionEnd":    [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:52417/hooks?source=claude-usage-tray", "timeout": 1 }] }],
    "UserPromptSubmit": [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:52417/hooks?source=claude-usage-tray", "timeout": 2 }] }],
    "SubagentStart": [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:52417/hooks?source=claude-usage-tray", "timeout": 2 }] }],
    "SubagentStop":  [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:52417/hooks?source=claude-usage-tray", "timeout": 2 }] }],
    "Stop":          [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:52417/hooks?source=claude-usage-tray", "timeout": 2 }] }],
    "PostToolUse":   [{ "matcher": "Bash|PowerShell|Agent|Workflow|Monitor|TaskStop",
                        "hooks": [{ "type": "http", "url": "http://127.0.0.1:52417/hooks?source=claude-usage-tray", "timeout": 2 }] }]
  }
}
```

- Tray nhận ra mục của chính nó qua `url` đúng dạng `http://127.0.0.1:<port>/hooks?source=claude-usage-tray` (host
  `127.0.0.1`, port bất kỳ, query `source=claude-usage-tray`), và chỉ thêm hoặc xoá đúng các mục đó. Hook khác của user
  giữ nguyên, kể cả hook trỏ `http://127.0.0.1:<port>/hooks` không có query đó. Route `/hooks` bỏ qua query khi định tuyến.
- Theo tài liệu, file watcher của Claude Code tự nạp lại khi `settings.json` đổi, nên các phiên đang mở nhận hook mới mà
  không cần khởi động lại. Điểm này cần kiểm thực tế (bước 1).
- Hook không gửi dữ liệu ra ngoài máy: chỉ tới loopback.

## Thiết kế

### Luồng dữ liệu

1. Claude Code gọi hook `http` → `McpHttpServer` nhận ở path `/hooks` (dùng chung chính sách từ chối Origin lạ và giới
   hạn kích thước body như `/mcp`), trả 200 ngay với body rỗng.
2. `HookEventParser` đọc JSON → các model sự kiện.
3. `TaskRegistry` (thread-safe) cập nhật phiên và task, rồi phát sự kiện `Changed`.
4. `TranscriptWatcher` theo dõi `transcript_path` của từng phiên đang mở: chỉ đọc phần mới thêm vào (giữ offset), tìm
   `<task-notification>` để đánh dấu task kết thúc.
5. `TaskMonitorWindow` + ViewModel nghe `Changed`, cập nhật trên Dispatcher. Đồng hồ thời gian chạy tick mỗi giây chỉ khi
   cửa sổ đang hiện.

### Thành phần mới (dự kiến, trong `src/ClaudeUsageTray/ClaudeUsageTray/`)

| Thành phần | Vai trò |
|---|---|
| `Tasks/TaskRegistry.cs` | Giữ phiên → task; thêm, kết thúc, dọn; phát `Changed` |
| `Tasks/HookEventParser.cs` | JSON hook → model; trích ID task nền từ `tool_response` |
| `Tasks/TranscriptWatcher.cs` | Đọc đuôi transcript, phát hiện `<task-notification>` |
| `Tasks/SessionLivenessChecker.cs` | Dọn phiên không còn sống (xem Giới hạn) |
| `Tasks/Models/*`, `Tasks/Enums/*` | `ClaudeSession`, `RunningTask`, `TaskKind` (Shell, Subagent, Workflow, Monitor), sự kiện hook |
| `Hooks/ClaudeHookInstaller.cs` | Cài, gỡ, cập nhật hook trong `~/.claude/settings.json`: đọc → sửa → ghi file tạm → đổi tên; giữ nguyên phần còn lại; có log |
| `UI/TaskMonitorWindow.xaml(.cs)` + ViewModel | Cửa sổ topmost, không hiện trên taskbar, kéo được, nhớ vị trí, theo theme sáng/tối |

### Sửa ở chỗ có sẵn

| Chỗ | Sửa |
|---|---|
| `Mcp/McpHttpServer.cs` | Định tuyến thêm path `/hooks` (hiện chỉ nhận `/mcp`) |
| `Tray/TrayIconHost.cs` | Menu tray thêm mục "Theo dõi task" (bật/tắt, có dấu tích) |
| `Config/Models/ConfigData.cs` | `TaskMonitorEnabled`, vị trí cửa sổ |
| `UI/SettingsWindow.xaml` | Công tắc tương ứng; đổi port MCP thì cập nhật URL của hook |
| `App.cs` | Dựng và nối các thành phần mới; tắt app thì KHÔNG gỡ hook (hook trỏ vào port chết là vô hại), chỉ gỡ khi user tắt tính năng |
| `Localization/` | Chuỗi en + vi |
| `README.md` | Mô tả tính năng, nói rõ tray sẽ sửa `~/.claude/settings.json` |

## Giới hạn và rủi ro

- **Định dạng nội bộ**: chuỗi `Command running in background with ID:` và dòng `<task-notification>` trong transcript
  không nằm trong tài liệu, có thể đổi theo phiên bản Claude Code. Giảm thiểu:
  - parser chịu lỗi;
  - `background_tasks` ở mỗi `Stop` dùng để đối chiếu, xoá task không còn trong danh sách;
  - ghi log khi không nhận dạng được.
- **Phiên đóng đột ngột** (tắt terminal, crash, không có `SessionEnd`): dọn phiên khi transcript không đổi quá N phút
  VÀ không còn task nền đang chạy, hoặc khi không còn tiến trình `claude` nào. Cách thứ hai cần kiểm thêm có map được
  tiến trình theo phiên không.
- **Task có trước khi bật theo dõi**: hook chỉ thấy sự kiện sau khi cài. Khi bật, có thể quét transcript của các phiên
  vừa có hoạt động để dựng lại task nền chưa kết thúc. Việc này để sau (giai đoạn 2).
- **Subagent bị kill**: tài liệu không nói `SubagentStop` có bắn không; dòng `<task-notification>` với status `killed`
  trong transcript phủ trường hợp này.
- **Subagent nội bộ** (gợi ý prompt, `/btw`) cũng bắn `SubagentStop`/`SubagentStart`: chỉ hiện subagent có thông tin từ
  `PostToolUse` của tool `Agent`, hoặc lọc theo `agent_type`.
- **Sửa `settings.json` của user** là thao tác nhạy cảm: ghi nguyên tử, giữ thứ tự và định dạng phần còn lại; JSON lỗi
  thì không ghi và báo user.

## Kết quả spike (2026-12-02, Claude Code 2.1.333)

Chạy `claude -p --settings <file>` với hook `http` trỏ vào listener ghi log; phiên có một lệnh shell nền, một lệnh shell
nền bị `TaskStop`, một subagent nền.

| Điểm cần xác nhận | Kết quả |
|---|---|
| `SessionStart` qua hook `http` | **Không bắn** (không có dòng nào). Tray tạo phiên lười khi gặp `session_id` lạ ở bất kỳ sự kiện nào; bỏ `SessionStart` khỏi danh sách hook |
| `SessionEnd` | Bắn, `reason: "other"` (chạy `-p`) |
| Lệnh shell nền bắt đầu | `PostToolUse` `Bash`: `tool_response.backgroundTaskId` có sẵn ID, không cần cắt chuỗi |
| Subagent nền | `SubagentStart` (`agent_id`) rồi `PostToolUse` `Agent` (`tool_response.agentId`, `description`, `resolvedModel`, `outputFile`); xong thì `SubagentStop` cùng `agent_id` |
| `TaskStop` | `PostToolUse` `TaskStop`: `tool_input.task_id`, `tool_response.task_type` (`local_bash`…); transcript **không** có `<task-notification>` cho task bị stop. Thêm `TaskStop` vào matcher để ẩn task ngay |
| `Stop.background_tasks` | Mảng `{id, type: "shell", status: "running", description, command}`; rỗng khi hết task |
| `<task-notification>` trong transcript | Dòng `{"type":"queue-operation","operation":"enqueue","content":"<task-notification>…<task-id>…<status>completed</status>…"}` ghi ngay khi task xong; cùng nội dung lặp lại ở dòng `type: "user"` sau đó |
| Header request | `Content-Type: application/json`, `User-Agent: axios/…`, không có `Origin` |
| Nạp nóng `settings.json` | Có: phiên mở từ trước khi tray cài hook vẫn gửi sự kiện ngay sau khi cài (kiểm khi chạy thử end-to-end) |

## Các bước thực hiện

1. **Thử nghiệm (spike)**: cài tay một hook `http` trỏ vào một listener ghi log. Chạy một phiên có subagent nền, lệnh
   shell nền, TaskStop. Xác nhận:
   - payload thật;
   - hook mới có được nạp nóng không;
   - `SubagentStop` có bắn khi bị kill không;
   - dòng `<task-notification>` xuất hiện đúng lúc.

   Chỉnh kế hoạch theo kết quả.
2. `TaskRegistry` + parser + model, kèm test đơn vị bằng payload mẫu từ bước 1.
3. Path `/hooks` trong `McpHttpServer`.
4. `TranscriptWatcher` + dọn phiên.
5. `ClaudeHookInstaller` (test trên file tạm, không đụng `settings.json` thật).
6. Cửa sổ, menu tray, Settings, i18n.
7. README; build, chạy thử end-to-end; review rồi commit trên nhánh `feat/task-monitor`.

## Ghi chú sau khi chạy thử

- WPF-UI gắn backdrop Mica lên `Application.MainWindow`; overlay mở trước Settings thì bị coi là MainWindow và mất trong suốt.
  `ThemeController` đặt MainWindow là cửa sổ Settings trước khi áp theme.
- `WindowChrome` và `ResizeMode=CanResize` không dùng cho overlay; đổi kích thước qua `WM_NCHITTEST`, `SC_SIZE`, `WM_SETCURSOR`.

## Dòng phiên chính (main session)

- Mỗi phiên trong registry đều hiện trong cửa sổ, kể cả khi không có task nền. Dưới tên thư mục có một dòng phiên chính:
  chấm tròn (màu nhấn khi đang chạy, mờ khi chờ) + trạng thái "Đang chạy" / "Đã dừng" (còn subagent/task nền thì "Đang tạm dừng") + thời gian từ lúc đổi trạng
  thái. Phiên chưa thấy prompt hay `Stop` nào (tạo lười bởi sự kiện khác) hiện "Phiên chính", không có đồng hồ.
- Hook mới `UserPromptSubmit` (timeout 2, không matcher) → `PromptSubmitted` → Đang chạy. `Stop` → Đang chờ; `Stop`
  thiếu `background_tasks` vẫn tính là hết lượt, chỉ không đối chiếu task. Tray không đọc, không lưu, không log nội dung
  prompt. Cài đặt cũ thiếu `UserPromptSubmit` được bổ sung khi tray khởi động (`Install` thấy bộ hook khác thì cài lại).
- Lượt không do user gõ (Claude chạy tiếp khi có `<task-notification>`, prompt của cron có thể không bắn
  `UserPromptSubmit`): `TranscriptWatcher` thấy dòng `type: "assistant"` (không phải `isSidechain`) có `timestamp` SAU
  lúc phiên chuyển sang chờ thì đổi lại Đang chạy. So `timestamp` để câu trả lời cuối của lượt vừa xong (ghi trước `Stop`)
  không bị tính. Giới hạn: chỉ nhận ra khi assistant đã ghi dòng đầu tiên (trễ tới một chu kỳ poll), và phụ thuộc định
  dạng transcript không có trong tài liệu.
- Ngắt bằng Esc không bắn hook `Stop`: `TranscriptWatcher` thấy dòng `type: "user"` (không `isSidechain`) có nội dung
  (chuỗi, hoặc mảng `{type:"text"}`) bắt đầu bằng `[Request interrupted by user` và `timestamp` SAU lúc chuyển sang chạy
  thì đổi sang Đang chờ (`MarkMainWaiting`). Đồng hồ trạng thái luôn lấy giờ của tray, không lấy `timestamp` transcript.
  Giới hạn còn lại: lượt kết thúc vì lỗi API mà không có `Stop` vẫn hiện Đang chạy tới prompt kế tiếp (hoặc quá hạn 4 giờ).
- Dọn phiên: phiên đang chạy không bị dọn theo mốc "không task, im 30 phút" mà chỉ theo `StaleSessionTimeout` (4 giờ);
  phiên đang chờ và không có task vẫn bị dọn sau 30 phút.

## Cron job (CronCreate)

- Matcher `PostToolUse` thêm `CronCreate|CronDelete|CronList`; installer so cấu hình đang có theo matcher nên máy đã cài bản cũ tự cập nhật ở lần bật kế.
- `CronCreate` thêm/thay job (`id`, lịch `humanSchedule` hoặc biểu thức cron, `prompt`, `recurring`, `nextFireAt` Unix ms); `CronDelete` bỏ theo `id`; `CronList` là danh sách đầy đủ của phiên nên thay toàn bộ cron của phiên (thiếu `recurring` thì giữ giá trị đã biết). `SessionEnd` bỏ hết cron của phiên. Thiếu `id`/lịch/`nextFireAt` thì log Warn và bỏ qua.
- Prompt của cron được đọc và hiển thị (một dòng, cắt ngắn) theo lựa chọn của user; prompt của `UserPromptSubmit` vẫn không đọc.
- Cron không phải tác vụ đang chạy: không tính vào số task, không đổi trạng thái/màu dòng phiên chính; hiện thành nhóm "Cron" riêng dưới danh sách task. Phiên chỉ có cron vẫn được giữ (không bị dọn như phiên rảnh) nên cửa sổ tự ẩn vẫn hiện.
- Giờ chạy kế chỉ lấy từ `nextFireAt`, không tự tính cron. Cron một lần: qua `nextFireAt` thì bỏ. Cron lặp (`recurring` true hoặc không rõ): vẫn hiện sau `nextFireAt` nhưng không hiện giờ chạy kế cũ, bỏ khi bị xoá, khi `CronList` không còn nó, hoặc sau 30 ngày kể từ lúc tray thấy lần đầu (Claude Code tự xoá cron lặp sau 30 ngày).
