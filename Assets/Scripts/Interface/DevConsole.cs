using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Voxelis;

/// <summary>
/// A lightweight in-game debug console / chatbox for the prototype.
///
/// - Sits in the bottom-left corner and mirrors every <c>Debug.Log</c> /
///   <c>Debug.LogWarning</c> / <c>Debug.LogError</c> via Unity's
///   <see cref="Application.logMessageReceived"/> event (no call sites need rewiring).
/// - Lets the user type commands. Press the toggle key (default backquote <c>`</c>) to
///   focus/unfocus the input line. While focused, gameplay input is suppressed via
///   <see cref="IsOpen"/>, which cooperating scripts check.
/// - Commands are registered through <see cref="RegisterCommand"/>, so extending the
///   command set is a one-liner from any script (see TitaniaConsoleCommands).
///
/// The UI hierarchy is authored in the DevConsole prefab. This component only controls
/// the serialized UI references at runtime.
/// </summary>
public sealed class DevConsole : MonoBehaviour
{
    // ---------------------------------------------------------------- Command registry

    public delegate void CommandHandler(string[] args);

    private readonly struct Command
    {
        public readonly string Name;
        public readonly string Description;
        public readonly string Usage;
        public readonly CommandHandler Handler;

        public Command(string name, string description, string usage, CommandHandler handler)
        {
            Name = name;
            Description = description;
            Usage = usage;
            Handler = handler;
        }
    }

    // Static so commands can be registered before the instance exists (e.g. from a
    // RuntimeInitializeOnLoadMethod). Case-insensitive command names.
    private static readonly Dictionary<string, Command> Commands =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Registers a console command. Safe to call at any time, including before the
    /// console instance is created. Re-registering the same name overwrites it.
    /// </summary>
    /// <param name="name">Command word, typed with or without a leading '/'.</param>
    /// <param name="handler">Receives the arguments that followed the command word.</param>
    /// <param name="description">One-line summary shown by /help.</param>
    /// <param name="usage">Optional usage hint, e.g. "/save &lt;path&gt;".</param>
    public static void RegisterCommand(
        string name,
        CommandHandler handler,
        string description = "",
        string usage = null)
    {
        if (string.IsNullOrWhiteSpace(name) || handler == null)
        {
            return;
        }

        name = name.TrimStart('/').Trim();
        Commands[name] = new Command(name, description, usage ?? "/" + name, handler);
    }

    /// <summary>Removes a previously registered command. Returns true if one was removed.</summary>
    public static bool UnregisterCommand(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return Commands.Remove(name.TrimStart('/').Trim());
    }

    // ---------------------------------------------------------------- Public API

    public static DevConsole Instance { get; private set; }

    /// <summary>True while the input line is focused. Gameplay scripts should skip their
    /// own input handling when this is true so typing does not leak into the game.</summary>
    public static bool IsOpen => Instance != null && Instance.isOpen;

    /// <summary>
    /// Runs a command line without the console being open, or even present.
    /// </summary>
    /// <remarks>
    /// The command table is static and the print helpers tolerate a missing instance, so nothing
    /// here needs the UI. This is the entry point for scripted playback (Timeline clips, cutscene
    /// hooks): the command runs exactly as if it had been typed, and any output still lands in the
    /// log for later inspection, but no console is shown and no keyboard focus is taken.
    /// </remarks>
    public static void Run(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return;
        }

        Instance?.AddLine("> " + commandLine, LineKind.Input);
        Execute(commandLine);
    }

    /// <summary>Writes a plain white line to the console (does not go to the Unity log).</summary>
    public static void Print(string message) => Instance?.AddLine(message, LineKind.Echo);

    /// <summary>Writes a yellow line to the console (does not go to the Unity log).</summary>
    public static void PrintWarning(string message) => Instance?.AddLine(message, LineKind.Warning);

    /// <summary>Writes a red line to the console (does not go to the Unity log).</summary>
    public static void PrintError(string message) => Instance?.AddLine(message, LineKind.Error);

    /// <summary>Clears every line currently shown in the console.</summary>
    public static void ClearLog()
    {
        if (Instance == null)
        {
            return;
        }

        Instance.lines.Clear();
        Instance.logDirty = true;
    }

    // ---------------------------------------------------------------- Configuration

    [Header("Input")]
    [SerializeField] private KeyCode toggleKey = KeyCode.BackQuote;

    [Header("Log")]
    [SerializeField] private int maxLines = 256;

    [Header("UI References")]
    [SerializeField] private Image background;
    [SerializeField] private RectTransform viewportRect;
    [SerializeField] private TextMeshProUGUI logText;
    [SerializeField] private TextMeshProUGUI inputText;

    // Held ↑/↓ history navigation: fire once, then repeat quickly after a short hold.
    private const float HistoryHoldDelaySeconds = 0.35f;
    private const float HistoryRepeatIntervalSeconds = 0.05f;

    // Pixels scrolled per mouse-wheel notch.
    private const float ScrollWheelStep = 30f;
    private const float DefaultLogWidth = 624f;

    // ---------------------------------------------------------------- Runtime state

    private enum LineKind { Log, Warning, Error, Echo, Input }

    private readonly struct Line
    {
        public readonly string Text;
        public readonly LineKind Kind;
        public Line(string text, LineKind kind) { Text = text; Kind = kind; }
    }

    private readonly List<Line> lines = new();
    private readonly StringBuilder input = new();
    private readonly List<string> history = new();
    private int historyIndex; // == history.Count means "editing a fresh line"

    private bool isOpen;
    private bool logDirty;

    private float scrollOffset;      // pixels scrolled up from the newest line (0 = pinned to bottom)
    private float logContentHeight;  // measured height of the full log text
    private float upNextRepeat;      // next allowed ↑ history step (unscaled time)
    private float downNextRepeat;    // next allowed ↓ history step (unscaled time)

    private RectTransform logRect;

    private CursorLockMode savedCursorLock;
    private bool savedCursorVisible;

    // ---------------------------------------------------------------- Lifecycle

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        if (!BindUi())
        {
            Instance = null;
            enabled = false;
            return;
        }

        RegisterBuiltInCommands();
        historyIndex = history.Count;

        AddLine("Dev console ready. Type /help for commands. Press ` to open/close.", LineKind.Echo);
        RefreshInputLine();
    }

    private bool BindUi()
    {
        if (background == null || viewportRect == null || logText == null || inputText == null)
        {
            Debug.LogError(
                "DevConsole is missing authored UI references. Use the DevConsole prefab.",
                this);
            return false;
        }

        logRect = logText.rectTransform;
        background.color = ClosedBackgroundColor;
        return true;
    }

    private void OnEnable()
    {
        Application.logMessageReceived += HandleUnityLog;
    }

    private void OnDisable()
    {
        Application.logMessageReceived -= HandleUnityLog;

        // Don't leave gameplay input suppressed if the console is disabled while focused.
        if (isOpen)
        {
            InputFocus.KeyboardCaptured = false;
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void Update()
    {
        if (Input.GetKeyDown(toggleKey))
        {
            SetOpen(!isOpen);
            return; // swallow the toggle key so it never reaches the input buffer
        }

        if (isOpen)
        {
            HandleTextInput();
        }
    }

    private void LateUpdate()
    {
        if (logDirty)
        {
            RebuildLogText();
            RecomputeLogHeight();
            logDirty = false;
        }

        ApplyScroll();

        if (isOpen)
        {
            RefreshInputLine(); // keeps the caret blinking
        }
    }

    // ---------------------------------------------------------------- Open / close

    private void SetOpen(bool open)
    {
        if (isOpen == open)
        {
            return;
        }

        isOpen = open;

        // Drive the shared engine-level gate so both game and engine input handlers
        // (e.g. VoxelisXDebugGUI) suppress their own polling while we have focus.
        InputFocus.KeyboardCaptured = open;

        if (open)
        {
            savedCursorLock = Cursor.lockState;
            savedCursorVisible = Cursor.visible;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            background.color = OpenBackgroundColor;
        }
        else
        {
            Cursor.lockState = savedCursorLock;
            Cursor.visible = savedCursorVisible;
            background.color = ClosedBackgroundColor;
        }

        RefreshInputLine();
    }

    // ---------------------------------------------------------------- Text input

    private void HandleTextInput()
    {
        foreach (char c in Input.inputString)
        {
            if (c == '\b')
            {
                if (input.Length > 0)
                {
                    input.Length -= 1;
                }
            }
            else if (c == '\n' || c == '\r')
            {
                Submit();
            }
            else if (!char.IsControl(c))
            {
                input.Append(c);
            }
        }

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            SetOpen(false);
            return;
        }

        // History navigation with hold-to-repeat.
        if (KeyRepeat(KeyCode.UpArrow, ref upNextRepeat))
        {
            RecallHistory(-1);
        }

        if (KeyRepeat(KeyCode.DownArrow, ref downNextRepeat))
        {
            RecallHistory(+1);
        }

        // Scroll the log with the mouse wheel and Page Up / Page Down.
        float wheel = Input.mouseScrollDelta.y;
        if (Mathf.Abs(wheel) > 0.01f)
        {
            scrollOffset += wheel * ScrollWheelStep;
        }

        float page = viewportRect.rect.height * 0.9f;
        if (Input.GetKeyDown(KeyCode.PageUp))
        {
            scrollOffset += page;
        }
        else if (Input.GetKeyDown(KeyCode.PageDown))
        {
            scrollOffset -= page;
        }
    }

    // Returns true on the initial press, then repeatedly while the key is held down.
    private static bool KeyRepeat(KeyCode key, ref float nextTime)
    {
        if (Input.GetKeyDown(key))
        {
            nextTime = Time.unscaledTime + HistoryHoldDelaySeconds;
            return true;
        }

        if (Input.GetKey(key) && Time.unscaledTime >= nextTime)
        {
            nextTime = Time.unscaledTime + HistoryRepeatIntervalSeconds;
            return true;
        }

        return false;
    }

    private void RecallHistory(int direction)
    {
        if (history.Count == 0)
        {
            return;
        }

        historyIndex = Mathf.Clamp(historyIndex + direction, 0, history.Count);

        input.Clear();
        if (historyIndex < history.Count)
        {
            input.Append(history[historyIndex]);
        }

        RefreshInputLine();
    }

    private void Submit()
    {
        string commandLine = input.ToString().Trim();
        input.Clear();

        if (commandLine.Length == 0)
        {
            RefreshInputLine();
            return;
        }

        AddLine("> " + commandLine, LineKind.Input);

        history.Add(commandLine);
        historyIndex = history.Count;
        scrollOffset = 0f; // snap back to the newest output

        Execute(commandLine);
        RefreshInputLine();
    }

    // ---------------------------------------------------------------- Execution

    private static void Execute(string commandLine)
    {
        List<string> tokens = Tokenize(commandLine.StartsWith("/")
            ? commandLine.Substring(1)
            : commandLine);

        if (tokens.Count == 0)
        {
            return;
        }

        string name = tokens[0];
        string[] args = tokens.GetRange(1, tokens.Count - 1).ToArray();

        if (!Commands.TryGetValue(name, out Command command))
        {
            PrintError($"Unknown command: '{name}'. Type /help for a list.");
            return;
        }

        try
        {
            command.Handler(args);
        }
        catch (Exception e)
        {
            PrintError($"/{name} failed: {e.Message}");
            // Route the full exception to the Unity log; it will echo back here too.
            Debug.LogException(e);
        }
    }

    // Splits on whitespace, honoring double-quoted spans so paths with spaces survive.
    private static List<string> Tokenize(string s)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (char c in s)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    // ---------------------------------------------------------------- Built-in commands

    private void RegisterBuiltInCommands()
    {
        RegisterCommand("help", HelpCommand, "List commands, or show usage for one.", "/help [command]");
        RegisterCommand("clear", _ => ClearLog(), "Clear the console log.", "/clear");
        RegisterCommand("echo", args => Print(string.Join(" ", args)), "Print text back to the console.", "/echo <text>");
    }

    private static void HelpCommand(string[] args)
    {
        if (args.Length > 0 && Commands.TryGetValue(args[0].TrimStart('/'), out Command one))
        {
            Print($"{one.Usage}  -  {one.Description}");
            return;
        }

        Print("Commands:");
        var sorted = new List<Command>(Commands.Values);
        sorted.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        foreach (Command c in sorted)
        {
            string usage = string.IsNullOrEmpty(c.Usage) ? "/" + c.Name : c.Usage;
            Print(string.IsNullOrEmpty(c.Description) ? usage : $"  {usage}  -  {c.Description}");
        }
    }

    // ---------------------------------------------------------------- Logging

    private void HandleUnityLog(string message, string stackTrace, LogType type)
    {
        LineKind kind = type switch
        {
            LogType.Warning => LineKind.Warning,
            LogType.Error or LogType.Exception or LogType.Assert => LineKind.Error,
            _ => LineKind.Log,
        };

        AddLine(message, kind);
    }

    private void AddLine(string text, LineKind kind)
    {
        if (text == null)
        {
            return;
        }

        // Split multi-line messages so each physical line is styled/clipped independently.
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == '\n')
            {
                lines.Add(new Line(text.Substring(start, i - start).TrimEnd('\r'), kind));
                start = i + 1;
            }
        }

        int overflow = lines.Count - maxLines;
        if (overflow > 0)
        {
            lines.RemoveRange(0, overflow);
        }

        logDirty = true;
    }

    // ---------------------------------------------------------------- Rendering

    private void RebuildLogText()
    {
        var sb = new StringBuilder(lines.Count * 48);
        foreach (Line line in lines)
        {
            // <noparse> keeps arbitrary '<' in log text from being read as TMP rich-text tags.
            sb.Append("<color=#").Append(ColorHex(line.Kind)).Append('>')
              .Append("<noparse>").Append(line.Text).Append("</noparse>")
              .Append("</color>\n");
        }

        logText.text = sb.ToString();
    }

    private void RecomputeLogHeight()
    {
        float width = viewportRect.rect.width;
        if (width < 1f)
        {
            width = logText.rectTransform.rect.width;
        }

        if (width < 1f)
        {
            width = DefaultLogWidth; // first frame, before layout resolves
        }

        float newHeight = logText.GetPreferredValues(logText.text, width, 0f).y;

        // If the user has scrolled up, grow the offset with the content so the lines they
        // are reading stay put as newer lines are appended below.
        float delta = newHeight - logContentHeight;
        if (scrollOffset > 0.5f && delta > 0f)
        {
            scrollOffset += delta;
        }

        logContentHeight = newHeight;
    }

    private void ApplyScroll()
    {
        if (logRect == null)
        {
            return;
        }

        float viewportHeight = viewportRect.rect.height;
        float maxScroll = Mathf.Max(0f, logContentHeight - viewportHeight);
        scrollOffset = Mathf.Clamp(scrollOffset, 0f, maxScroll);

        // Bottom-anchored content: y = 0 pins the newest line to the viewport bottom;
        // a positive scrollOffset slides the block down to reveal older lines above.
        logRect.offsetMin = new Vector2(0f, -scrollOffset);
        logRect.offsetMax = new Vector2(0f, logContentHeight - scrollOffset);
    }

    private void RefreshInputLine()
    {
        if (!isOpen)
        {
            inputText.text = "<color=#5A6472><noparse>` open console</noparse></color>";
            return;
        }

        bool caretOn = (Time.unscaledTime * 2f) % 1f < 0.5f;
        string caret = caretOn ? "|" : " ";
        inputText.text =
            $"<color=#7FE0FF>></color> <noparse>{input}</noparse><color=#7FE0FF>{caret}</color>";
    }

    private static string ColorHex(LineKind kind) => kind switch
    {
        LineKind.Warning => "FFD24A",
        LineKind.Error => "FF6161",
        LineKind.Echo => "FFFFFF",
        LineKind.Input => "8BE0FF",
        _ => "C8C8C8",
    };

    private static readonly Color ClosedBackgroundColor = new(0f, 0f, 0f, 0.35f);
    private static readonly Color OpenBackgroundColor = new(0f, 0f, 0f, 0.62f);
}
