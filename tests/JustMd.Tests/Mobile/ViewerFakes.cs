using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JustMd.Core;
using JustMd.Core.Settings;
using JustMd.Core.Tabs;
using JustMd.Mobile.Core;

namespace JustMd.Tests.Mobile
{
    /// <summary>Runs a test on one thread that also gets every continuation back, like an app's main thread.</summary>
    internal sealed class MainThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public static void Run(Func<Task> test)
        {
            SynchronizationContext? previous = Current;
            var context = new MainThread();
            SetSynchronizationContext(context);
            try
            {
                Task task = test();
                task.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
                foreach ((SendOrPostCallback callback, object? state) in context._queue.GetConsumingEnumerable())
                {
                    callback(state);
                }

                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public static void AssertCurrent() => Assert.IsType<MainThread>(Current);

        public static void AssertNotCurrent() => Assert.IsNotType<MainThread>(Current);
    }

    internal sealed class FakeDocuments : IDocumentSource
    {
        private readonly ConcurrentDictionary<string, Func<byte[]>> _contents = new();
        private readonly ConcurrentDictionary<string, int> _reads = new();

        public ConcurrentDictionary<string, string> Names { get; } = new();

        public ConcurrentDictionary<string, string> Locations { get; } = new();

        public List<string> Released { get; } = new();

        /// <summary>Set to hold every name lookup until the test lets it go.</summary>
        public ManualResetEventSlim? NameGate { get; set; }

        public void Add(string key, string text) => Add(key, Encoding.UTF8.GetBytes(text));

        public void Add(string key, byte[] bytes) => _contents[key] = () => bytes;

        public void AddBlocked(string key, string text, ManualResetEventSlim gate) => _contents[key] = () =>
        {
            gate.Wait();
            return Encoding.UTF8.GetBytes(text);
        };

        public void Remove(string key) => _contents.TryRemove(key, out _);

        public void Fail(string key, Exception error) => _contents[key] = () => throw error;

        public int Reads(string key) => _reads.GetValueOrDefault(key);

        /// <summary>Documents that can be read but not changed.</summary>
        public ConcurrentDictionary<string, bool> ReadOnly { get; } = new();

        public List<(string Key, string Text)> Writes { get; } = new();

        /// <summary>Set to make every write fail.</summary>
        public Exception? WriteError { get; set; }

        /// <summary>Set to store something else than what was written.</summary>
        public Func<byte[], byte[]>? Garble { get; set; }

        /// <summary>Called on every write, before anything is stored.</summary>
        public Action? Writing { get; set; }

        /// <summary>Called with the key after every write, before anything can read the document back.</summary>
        public Action<string>? AfterWrite { get; set; }

        public string TextOf(string key) => Encoding.UTF8.GetString(_contents[key]());

        public void WriteAllBytes(string key, byte[] bytes)
        {
            MainThread.AssertNotCurrent();
            Writing?.Invoke();
            if (WriteError != null)
            {
                throw WriteError;
            }

            if (ReadOnly.ContainsKey(key))
            {
                throw new UnauthorizedAccessException();
            }

            Writes.Add((key, Encoding.UTF8.GetString(bytes)));
            Add(key, Garble?.Invoke(bytes) ?? bytes);
            AfterWrite?.Invoke(key);
        }

        public bool CanWrite(string key)
        {
            MainThread.AssertNotCurrent();
            return _contents.ContainsKey(key) && !ReadOnly.ContainsKey(key);
        }

        public byte[] ReadAllBytes(string key, long maxBytes)
        {
            MainThread.AssertNotCurrent();
            _reads.AddOrUpdate(key, 1, (_, count) => count + 1);
            byte[] bytes = _contents.TryGetValue(key, out Func<byte[]>? read) ? read() : throw new FileNotFoundException();
            return bytes.Length <= maxBytes ? bytes : throw new InvalidDataException($"The file is larger than {maxBytes / (1024 * 1024)} MB.");
        }

        public string? GetDisplayName(string key)
        {
            MainThread.AssertNotCurrent();
            NameGate?.Wait();
            return Names.GetValueOrDefault(key);
        }

        public string? DescribeLocation(string key)
        {
            MainThread.AssertNotCurrent();
            return Locations.GetValueOrDefault(key);
        }

        public bool CanRead(string key)
        {
            MainThread.AssertNotCurrent();
            return _contents.ContainsKey(key);
        }

        public void Release(string key) => Released.Add(key);
    }

    public enum PageAnswer
    {
        Text,
        TooLarge,
        Failed,
        None,
    }

    /// <summary>What the page's editor holds for a tab.</summary>
    internal sealed class FakeEditor
    {
        public int Revision { get; init; }

        public string Markdown { get; set; } = string.Empty;

        public bool Rtl { get; set; }
    }

    /// <summary>Records what the page is sent and keeps its editors, so it can answer "requestContent" like the real one.</summary>
    internal sealed class FakePage : IPageChannel
    {
        public List<JsonElement> Messages { get; } = new();

        public Dictionary<int, FakeEditor> Editors { get; } = new();

        public PageAnswer Answer { get; set; }

        /// <summary>Delivers a message to the controller; without it the page never answers.</summary>
        public Func<string, Task>? Send { get; set; }

        public void Post(string json)
        {
            MainThread.AssertCurrent();
            JsonElement message = JsonDocument.Parse(json).RootElement;
            Messages.Add(message);
            int tabId = Number(message, "tabId");
            switch (Text(message, "type"))
            {
                case "edit":
                    int revision = Number(message, "revision");
                    if (!Editors.TryGetValue(tabId, out FakeEditor? shown) || shown.Revision != revision)
                    {
                        bool draft = message.TryGetProperty("draft", out _);
                        Editors[tabId] = new FakeEditor
                        {
                            Revision = revision,
                            Markdown = Text(message, draft ? "draft" : "markdown"),
                            Rtl = Flag(message, draft ? "draftRtl" : "rtl"),
                        };
                    }

                    break;

                case "exitEdit":
                    Editors.Remove(tabId);
                    break;

                case "requestContent" when Send != null && Answer != PageAnswer.None && Editors.TryGetValue(tabId, out FakeEditor? editor):
                    int requestId = Number(message, "requestId");
                    string answer = Answer switch
                    {
                        PageAnswer.TooLarge => JsonSerializer.Serialize(new { type = "editorContent", tabId, requestId, error = "tooLarge" }),
                        PageAnswer.Failed => JsonSerializer.Serialize(new { type = "editorContent", tabId, requestId, error = "failed" }),
                        _ => JsonSerializer.Serialize(new { type = "editorContent", tabId, requestId, markdown = editor.Markdown, rtl = editor.Rtl }),
                    };
                    SynchronizationContext.Current!.Post(_ => Send(answer), null); // the bridge never answers inside the call
                    break;
            }
        }

        /// <summary>The Peek flag of every "requestContent", in order.</summary>
        public bool[] Peeks => Messages.Where(m => Text(m, "type") == "requestContent").Select(m => Flag(m, "peek")).ToArray();

        /// <summary>The entry of the tab at a position in the strip.</summary>
        public JsonElement Tab(int index) => Last("tabs").GetProperty("tabs")[index];

        public string[] Types => Messages.Select(m => m.GetProperty("type").GetString()!).ToArray();

        public JsonElement Last(string type) => Messages.Last(m => m.GetProperty("type").GetString() == type);

        public int Count(string type) => Types.Count(t => t == type);

        public string[] TabNames => Last("tabs").GetProperty("tabs").EnumerateArray().Select(t => Text(t, "name")).ToArray();

        public string[] RecentNames => Last("recent").GetProperty("recent").EnumerateArray().Select(t => Text(t, "name")).ToArray();

        public bool[] RecentOpen => Last("recent").GetProperty("recent").EnumerateArray().Select(t => Flag(t, "open")).ToArray();

        public double Zoom => Last("zoom").GetProperty("zoom").GetDouble();

        /// <summary>The id of the tab at a position in the strip.</summary>
        public int TabId(int index) => Last("tabs").GetProperty("tabs")[index].GetProperty("id").GetInt32();

        public int ActiveTabId => Number(Last("tabs"), "activeTabId");

        public int RecentRevision => Number(Last("recent"), "revision");

        // Messages leave default values out.
        public static string Text(JsonElement message, string name) =>
            message.TryGetProperty(name, out JsonElement value) ? value.GetString() ?? string.Empty : string.Empty;

        public static int Number(JsonElement message, string name) =>
            message.TryGetProperty(name, out JsonElement value) ? value.GetInt32() : 0;

        public static bool Flag(JsonElement message, string name) =>
            message.TryGetProperty(name, out JsonElement value) && value.GetBoolean();
    }

    internal sealed class FakeUi : IPlatformUi
    {
        public IReadOnlyList<DocumentRef> Picked { get; set; } = Array.Empty<DocumentRef>();

        public int Picks { get; private set; }

        public ExternalLinkChoice LinkChoice { get; set; }

        public List<(Uri Uri, ExternalLinkInfo Info)> LinksAsked { get; } = new();

        public bool OpenWorks { get; set; } = true;

        public List<Uri> Opened { get; } = new();

        public bool ClipboardWorks { get; set; } = true;

        public List<string> Clipboard { get; } = new();

        public List<string> Alerts { get; } = new();

        public bool Accept { get; set; }

        public List<(string Message, string Accept, string Cancel)> Questions { get; } = new();

        /// <summary>The answers to the next three-way questions; Cancel when there are none left.</summary>
        public Queue<ThreeWayChoice> Choices { get; } = new();

        public List<(string Message, string Yes, string No, string Cancel)> ThreeWayQuestions { get; } = new();

        /// <summary>Called while a three-way question is on screen.</summary>
        public Func<Task>? DuringQuestion { get; set; }

        /// <summary>The next answer of the "save as" screen; null cancels it.</summary>
        public DocumentRef? SaveTarget { get; set; }

        public List<string> SuggestedNames { get; } = new();

        /// <summary>For each "save as" screen, whether it was to create a plain-text document.</summary>
        public List<bool> PlainTargets { get; } = new();

        public bool SystemDark { get; set; }

        public List<bool> Themes { get; } = new();

        public int SavesScheduled { get; private set; }

        public bool IsSystemDark => SystemDark;

        public Task<IReadOnlyList<DocumentRef>> PickDocumentsAsync()
        {
            MainThread.AssertCurrent();
            Picks++;
            return Task.FromResult(Picked);
        }

        public Task<DocumentRef?> PickSaveTargetAsync(string suggestedName, bool isPlain)
        {
            MainThread.AssertCurrent();
            SuggestedNames.Add(suggestedName);
            PlainTargets.Add(isPlain);
            return Task.FromResult(SaveTarget);
        }

        public async Task<ThreeWayChoice> ConfirmThreeWayAsync(string message, string yesLabel, string noLabel, string cancelLabel)
        {
            MainThread.AssertCurrent();
            ThreeWayQuestions.Add((message, yesLabel, noLabel, cancelLabel));
            if (DuringQuestion != null)
            {
                await DuringQuestion();
            }

            return Choices.TryDequeue(out ThreeWayChoice choice) ? choice : ThreeWayChoice.Cancel;
        }

        public Task<ExternalLinkChoice> ConfirmExternalLinkAsync(Uri uri, ExternalLinkInfo info)
        {
            MainThread.AssertCurrent();
            LinksAsked.Add((uri, info));
            return Task.FromResult(LinkChoice);
        }

        public bool OpenExternal(Uri uri)
        {
            MainThread.AssertCurrent();
            Opened.Add(uri);
            return OpenWorks;
        }

        public bool SetClipboardText(string text)
        {
            MainThread.AssertCurrent();
            Clipboard.Add(text);
            return ClipboardWorks;
        }

        public Task AlertAsync(string message)
        {
            MainThread.AssertCurrent();
            Alerts.Add(message);
            return Task.CompletedTask;
        }

        public Task<bool> ConfirmAsync(string message, string acceptLabel, string cancelLabel)
        {
            MainThread.AssertCurrent();
            Questions.Add((message, acceptLabel, cancelLabel));
            return Task.FromResult(Accept);
        }

        public void ApplyTheme(bool dark)
        {
            MainThread.AssertCurrent();
            Themes.Add(dark);
        }

        public void ScheduleSave()
        {
            MainThread.AssertCurrent();
            SavesScheduled++;
        }
    }

    /// <summary>A controller over fakes, with its settings in a temporary file.</summary>
    internal sealed class ViewerHarness : IDisposable
    {
        private readonly TempDirectory _directory = new();
        private ViewerController? _controller;

        public FakeDocuments Documents { get; } = new();

        public FakePage Page { get; private set; } = new();

        public FakeUi Ui { get; } = new();

        public SettingsStore Store => new(_directory.Combine("settings.json"), DocumentKeys.FilePathsAndContentUris);

        public DraftStore Drafts => new(_directory.Combine("drafts"));

        /// <summary>Created on first use, so a test can save settings and drafts before.</summary>
        public ViewerController Controller
        {
            get
            {
                if (_controller == null)
                {
                    var controller = new ViewerController(Store, Documents, Page, Ui, Drafts);
                    Page.Send = controller.HandleMessageAsync;
                    _controller = controller;
                }

                return _controller;
            }
        }

        /// <summary>The app was killed and starts again: only what is stored is left.</summary>
        public void Restart()
        {
            _controller = null;
            Page = new FakePage();
        }

        /// <summary>The page process died. Its editors are gone; "ready" is up to the test.</summary>
        public void LosePage()
        {
            Controller.OnPageLost();
            Page.Editors.Clear();
        }

        /// <summary>Opens a document, or a new file for null, and starts editing it.</summary>
        public async Task Edit(string? key)
        {
            if (key == null)
            {
                await Send("{\"type\":\"newFile\"}");
                return;
            }

            await Open(key);
            await Send($"{{\"type\":\"enterEdit\",\"tabId\":{Page.ActiveTabId}}}");
        }

        /// <summary>Changes the text in the active tab's editor.</summary>
        /// <param name="report">False for a change the page has not reported yet.</param>
        public async Task Type(string markdown, bool report = true)
        {
            Page.Editors[Page.ActiveTabId].Markdown = markdown;
            if (report)
            {
                await ReportDirty(true);
            }
        }

        public Task ReportDirty(bool dirty) =>
            Send($"{{\"type\":\"editorDirty\",\"tabId\":{Page.ActiveTabId},\"dirty\":{(dirty ? "true" : "false")}}}");

        /// <summary>Sends a command for the active tab.</summary>
        public Task Active(string type) => Send($"{{\"type\":\"{type}\",\"tabId\":{Page.ActiveTabId}}}");

        public Task Send(string json) => Controller.HandleMessageAsync(json);

        public Task Ready() => Send("{\"type\":\"ready\"}");

        public Task Open(params string[] keys) =>
            Controller.OpenDocumentsAsync(keys.Select(k => new DocumentRef(k, null)).ToList());

        public Task Tab(string type, int index) => Send($"{{\"type\":\"{type}\",\"tabId\":{Page.TabId(index)}}}");

        public Task Recent(string type, int index, int? revision = null) =>
            Send($"{{\"type\":\"{type}\",\"index\":{index},\"revision\":{revision ?? Page.RecentRevision}}}");

        public Task Link(string href) => Send(JsonSerializer.Serialize(new { type = "link", href }));

        public void Dispose() => _directory.Dispose();
    }
}
