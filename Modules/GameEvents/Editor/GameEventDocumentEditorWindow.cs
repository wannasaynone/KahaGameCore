using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Cysharp.Threading.Tasks;
using KahaGameCore.Effects;
using KahaGameCore.Parameters;
using KahaGameCore.Parameters.Editor;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KahaGameCore.GameEvents.Editor
{
    public sealed class GameEventDocumentEditorWindow : EditorWindow
    {
        private enum EditorTab
        {
            GameEvent,
            EventCatalog,
            ParameterTables,
            TriggerTimings,
            Commands,
            SceneTriggers
        }

        internal enum ConditionSetupState
        {
            SelectParameterTable,
            AddConditionParameter,
            Ready
        }

        internal enum CommandArgumentEditorKind
        {
            Text,
            Options,
            ParameterKey,
            Boolean
        }

        private static readonly ParameterType[] AllParameterTypes =
            { ParameterType.Int, ParameterType.Float, ParameterType.Bool, ParameterType.String };
        private static readonly string[] BoolValueLabels = { "TRUE", "FALSE" };

        private static GUIStyle cardStyle;
        private static GUIStyle sectionTitleStyle;
        private static GUIStyle commandTitleStyle;
        private static GUIStyle eventToolbarButtonStyle;
        private static GUIStyle prominentSaveButtonStyle;

        [SerializeField] private GameEventEditorSession session;
        [SerializeField] private List<GameEventCommandDraft> commandDrafts =
            new List<GameEventCommandDraft>();
        [SerializeField] private string statusMessage;
        [SerializeField] private MessageType statusType = MessageType.Info;
        [SerializeField] private EditorTab selectedTab;
        [SerializeField] private Vector2 gameEventScrollPosition;
        [NonSerialized] private bool projectAssetsRefreshPending;
        [NonSerialized] private bool allCachesRefreshPending;
        [SerializeField] private Vector2 eventCatalogScrollPosition;
        [SerializeField] private Vector2 parameterTableScrollPosition;
        [SerializeField] private Vector2 commandCatalogScrollPosition;
        [SerializeField] private Vector2 timingCatalogScrollPosition;
        [SerializeField] private Vector2 sceneTriggerScrollPosition;
        [SerializeField] private string conditionEditorError;
        [SerializeField] private bool parameterTablesFoldout = true;
        [SerializeField] private bool serializedPreviewFoldout;
        [SerializeField] private ParameterTableWorkspace parameterWorkspace =
            new ParameterTableWorkspace();

        [NonSerialized] private GameEventProjectAuthoringCatalog catalog;
        [NonSerialized] private GameEventParameterUsageIndex parameterUsageIndex;
        [NonSerialized] private string parameterUsageSignature;
        [NonSerialized] private IReadOnlyList<GameEventCommandReference> commandReferences;
        [NonSerialized] private IReadOnlyList<string> commandReferenceWarnings;
        [NonSerialized] private string commandReferenceSignature;
        [NonSerialized] private GameEventProjectReferences projectReferences;
        [NonSerialized] private string projectReferencesAssetPath;
        [NonSerialized] private DateTime projectReferencesSearchedAt;
        [NonSerialized] private GameEventCatalogAsset selectedEventCatalog;
        [NonSerialized] private List<TextAsset> selectedParameterTables;
        [NonSerialized] private GameEventConditionGroupDraft conditionRoot;
        [NonSerialized] private readonly Dictionary<GameEventCommandDraft, IfConditionCache>
            ifConditionCaches = new Dictionary<GameEventCommandDraft, IfConditionCache>();
        [NonSerialized] private GameEventCatalogEditorPanel eventCatalogEditor;

        // 存 draft 而不是列號：指令移動後仍定位到同一筆，刪除或換事件後自動失效。
        [NonSerialized] private GameEventCommandDraft statusCommand;
        [NonSerialized] private GameEventCommandDraft pendingLocateCommand;
        [NonSerialized] private GameEventCommandDraft flashingCommand;
        [NonSerialized] private double flashStartedAt;

        private GameEventCatalogEditorPanel EventCatalogEditor
        {
            get
            {
                if (eventCatalogEditor == null)
                {
                    eventCatalogEditor = new GameEventCatalogEditorPanel();
                    eventCatalogEditor.SetCatalog(GetSelectedEventCatalog());
                }

                return eventCatalogEditor;
            }
        }

        [NonSerialized] private ParameterReferenceCheckPanel referenceCheckPanel;

        private ParameterReferenceCheckPanel ReferenceCheckPanel =>
            referenceCheckPanel ??= new ParameterReferenceCheckPanel(
                search: key =>
                {
                    ParameterWorkspace.OverviewSearchText = key;
                    GUI.FocusControl(null);
                    Repaint();
                },
                repaint: Repaint);

        private ParameterTableWorkspace ParameterWorkspace
        {
            get
            {
                if (parameterWorkspace == null)
                {
                    parameterWorkspace = new ParameterTableWorkspace();
                }

                return parameterWorkspace;
            }
        }

        private static GUIStyle CardStyle
        {
            get
            {
                if (cardStyle == null)
                {
                    cardStyle = new GUIStyle(EditorStyles.helpBox)
                    {
                        padding = new RectOffset(14, 14, 12, 12),
                        margin = new RectOffset(8, 8, 5, 8)
                    };
                }

                return cardStyle;
            }
        }

        private static GUIStyle SectionTitleStyle
        {
            get
            {
                if (sectionTitleStyle == null)
                {
                    sectionTitleStyle = new GUIStyle(EditorStyles.boldLabel)
                    {
                        fontSize = 15,
                        margin = new RectOffset(0, 0, 0, 3)
                    };
                }

                return sectionTitleStyle;
            }
        }

        private static GUIStyle CommandTitleStyle
        {
            get
            {
                if (commandTitleStyle == null)
                {
                    commandTitleStyle = new GUIStyle(EditorStyles.boldLabel)
                    {
                        fontSize = 12
                    };
                }

                return commandTitleStyle;
            }
        }

        private static GUIStyle EventToolbarButtonStyle
        {
            get
            {
                if (eventToolbarButtonStyle == null)
                {
                    eventToolbarButtonStyle = new GUIStyle(GUI.skin.button)
                    {
                        fontSize = 12,
                        fontStyle = FontStyle.Bold,
                        fixedHeight = 34f,
                        margin = new RectOffset(2, 2, 2, 2),
                        padding = new RectOffset(12, 12, 4, 4)
                    };
                }

                return eventToolbarButtonStyle;
            }
        }

        private static GUIStyle ProminentSaveButtonStyle
        {
            get
            {
                if (prominentSaveButtonStyle == null)
                {
                    prominentSaveButtonStyle = new GUIStyle(GUI.skin.button)
                    {
                        fontSize = 15,
                        fontStyle = FontStyle.Bold,
                        fixedHeight = 46f,
                        margin = new RectOffset(8, 8, 6, 6)
                    };
                    prominentSaveButtonStyle.normal.textColor = Color.white;
                    prominentSaveButtonStyle.hover.textColor = Color.white;
                    prominentSaveButtonStyle.active.textColor = Color.white;
                    prominentSaveButtonStyle.focused.textColor = Color.white;
                }

                return prominentSaveButtonStyle;
            }
        }

        [MenuItem("KahaGameCore/遊戲事件/遊戲事件編輯器")]
        public static void OpenWindow()
        {
            OpenWindow(null);
        }

        internal static void OpenWindow(TextAsset eventAsset)
        {
            GameEventDocumentEditorWindow window =
                GetWindow<GameEventDocumentEditorWindow>();
            window.titleContent = new GUIContent("遊戲事件");
            window.minSize = new Vector2(980f, 680f);
            window.Show();

            if (eventAsset != null)
            {
                window.OpenCatalogEvent(eventAsset);
            }
        }

        internal static bool HasUnsavedParameterChangesInOpenWindows()
        {
            return Resources
                .FindObjectsOfTypeAll<GameEventDocumentEditorWindow>()
                .Any(window => window.ParameterWorkspace.HasUnsavedChanges);
        }

        internal static void ReloadParameterWorkspacesAfterExternalSave()
        {
            foreach (GameEventDocumentEditorWindow window in
                     Resources.FindObjectsOfTypeAll<GameEventDocumentEditorWindow>())
            {
                try
                {
                    window.ParameterWorkspace.ReloadAll();
                    window.RefreshCatalog(false);
                    window.SyncUnsavedState();
                    window.Repaint();
                }
                catch (Exception exception)
                {
                    window.SetStatus(
                        "外部參數變更已儲存，但 Game Event Editor 無法重新載入：" +
                        exception.Message,
                        MessageType.Warning);
                }
            }
        }

        internal static void RepaintOpenWindows()
        {
            foreach (GameEventDocumentEditorWindow window in
                     Resources.FindObjectsOfTypeAll<GameEventDocumentEditorWindow>())
            {
                window.Repaint();
            }
        }

        private void OnEnable()
        {
            EditorApplication.hierarchyChanged -= Repaint;
            EditorApplication.hierarchyChanged += Repaint;
            titleContent = new GUIContent("遊戲事件");
            minSize = new Vector2(980f, 680f);
            saveChangesMessage =
                "要儲存此遊戲事件與所有參數表變更嗎？";
            if (session == null)
            {
                session = new GameEventEditorSession();
                session.ClearDocument();
            }

            RefreshProjectAssets();
            RefreshConditionDrafts();
            RefreshCommandDrafts();
            SyncUnsavedState();
        }

        private void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Repaint;
            EffectCommandArgumentOptionCatalog.StopAllPreviews();
        }

        private void OnFocus()
        {
            RequestProjectAssetsRefresh();
        }

        private void OnProjectChange()
        {
            RequestProjectAssetsRefresh();
        }

        // 專案資產變更（例如刪除目前開啟的事件檔）可能在同一輪 GUI 事件的 Layout 與
        // Repaint 之間通知；若當下就關閉文件，兩次繪製的版面不同，會造成
        // "Invalid GUILayout state"。改為延到下一次 Layout 開始時才套用。
        private void RequestProjectAssetsRefresh()
        {
            projectAssetsRefreshPending = true;
            Repaint();
        }

        private void RefreshProjectAssets()
        {
            string deletedEventPath = session != null ? session.AssetPath : null;
            bool eventWasDeleted = session != null && session.ResetIfAssetMissing();

            LoadEventCatalogSettings();
            LoadParameterTableSettings();
            ParameterWorkspace.Bind(selectedParameterTables);
            EventCatalogEditor.SetCatalog(GetSelectedEventCatalog());
            // SetCatalog 在同一個目錄時不會重讀；事件檔被刪除或修改後仍要更新快取。
            EventCatalogEditor.Refresh();
            RefreshCatalog(false);

            if (eventWasDeleted)
            {
                RefreshConditionDrafts();
                RefreshCommandDrafts();
                SetStatus(
                    $"已關閉被刪除的遊戲事件：{deletedEventPath}",
                    MessageType.Warning);
            }
            Repaint();
        }

        private void RefreshAllCaches()
        {
            AssetDatabase.Refresh();
            EffectCommandArgumentOptionCatalog.Reset();
            EffectCommandArgumentEditorCatalog.Reset();
            ifConditionCaches.Clear();
            projectReferences = null;
            projectReferencesAssetPath = null;

            RefreshProjectAssets();

            bool parameterTablesKept = ParameterWorkspace.HasUnsavedChanges;
            if (!parameterTablesKept)
            {
                try
                {
                    ParameterWorkspace.ReloadAll();
                }
                catch (Exception exception)
                {
                    SetStatus("無法重新讀取參數表：" + exception.Message, MessageType.Error);
                    return;
                }
            }

            RefreshCatalog(true);
            if (parameterTablesKept)
            {
                SetStatus(
                    statusMessage + "\n參數表有尚未儲存的變更，保留目前內容、未重新讀取。",
                    statusType == MessageType.Error ? MessageType.Error : MessageType.Warning);
            }
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.Layout && projectAssetsRefreshPending)
            {
                projectAssetsRefreshPending = false;
                RefreshProjectAssets();
            }

            if (Event.current.type == EventType.Layout && allCachesRefreshPending)
            {
                allCachesRefreshPending = false;
                RefreshAllCaches();
            }

            if (selectedEventCatalog == null)
            {
                DrawEventCatalogSetup();
                SyncUnsavedState();
                return;
            }

            DrawEventCatalogSelector();
            DrawTabs();
            if (selectedTab == EditorTab.GameEvent && session.HasOpenFile)
            {
                DrawToolbar();
            }
            switch (selectedTab)
            {
                case EditorTab.GameEvent:
                    gameEventScrollPosition = EditorGUILayout.BeginScrollView(
                        gameEventScrollPosition);
                    EditorGUILayout.Space();
                    if (session.HasOpenFile)
                    {
                        DrawDocumentFields();
                    }
                    else
                    {
                        DrawGameEventDocumentSetup();
                    }
                    EditorGUILayout.Space();
                    break;
                case EditorTab.EventCatalog:
                    eventCatalogScrollPosition = EditorGUILayout.BeginScrollView(
                        eventCatalogScrollPosition);
                    EditorGUILayout.Space();
                    DrawEventCatalogSettings();
                    EditorGUILayout.Space();
                    break;
                case EditorTab.ParameterTables:
                    parameterTableScrollPosition = EditorGUILayout.BeginScrollView(
                        parameterTableScrollPosition);
                    EditorGUILayout.Space();
                    DrawParameterTableSettings();
                    EditorGUILayout.Space();
                    break;
                case EditorTab.Commands:
                    commandCatalogScrollPosition = EditorGUILayout.BeginScrollView(
                        commandCatalogScrollPosition);
                    EditorGUILayout.Space();
                    DrawCommandCatalogSettings();
                    EditorGUILayout.Space();
                    break;
                case EditorTab.TriggerTimings:
                    timingCatalogScrollPosition = EditorGUILayout.BeginScrollView(
                        timingCatalogScrollPosition);
                    EditorGUILayout.Space();
                    DrawTriggerTimingSettings();
                    EditorGUILayout.Space();
                    break;
                case EditorTab.SceneTriggers:
                    sceneTriggerScrollPosition = EditorGUILayout.BeginScrollView(
                        sceneTriggerScrollPosition);
                    EditorGUILayout.Space();
                    using (new EditorGUILayout.VerticalScope(CardStyle))
                    {
                        DrawSceneTriggerOverview();
                    }
                    EditorGUILayout.Space();
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            EditorGUILayout.EndScrollView();
            DrawStatus();
            SyncUnsavedState();
        }

        private void DrawTabs()
        {
            string gameEventLabel = session != null && session.IsDirty
                ? "事件編輯 *"
                : "事件編輯";
            string parameterLabel = ParameterWorkspace.HasUnsavedChanges
                ? "參數表 *"
                : "參數表";
            selectedTab = (EditorTab)GUILayout.Toolbar(
                (int)selectedTab,
                new[]
                {
                    gameEventLabel,
                    "事件目錄",
                    parameterLabel,
                    "觸發時機",
                    "指令設定",
                    "場景 Trigger"
                },
                GUILayout.Height(26f));
        }

        public override void SaveChanges()
        {
            if (ParameterWorkspace.HasUnsavedChanges && !SaveAllParameterTables())
            {
                return;
            }

            if (session != null && session.IsDirty && !SaveCurrentDocument())
            {
                return;
            }

            base.SaveChanges();
        }

        public override void DiscardChanges()
        {
            session?.MarkClean();
            try
            {
                ParameterWorkspace.ReloadAll();
                RefreshCatalog(false);
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }
            SyncUnsavedState();
            base.DiscardChanges();
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawSectionHeader(
                    "事件操作",
                    "新增或開啟事件請從這裡開始；下方「建立新的」會建立事件目錄。");

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(
                            new GUIContent(
                                "＋ 新增事件",
                                "建立新的 .gameevent.json 檔案並開始編輯。"),
                            EventToolbarButtonStyle,
                            GUILayout.MinWidth(124f)) &&
                        ConfirmDiscardChanges())
                    {
                        CreateNewDocumentFile();
                    }

                    if (GUILayout.Button(
                            new GUIContent(
                                "開啟事件…",
                                "選擇既有的 .gameevent.json 檔案。"),
                            EventToolbarButtonStyle,
                            GUILayout.MinWidth(124f)) &&
                        ConfirmDiscardChanges())
                    {
                        LoadFromDialog();
                    }

                    GUILayout.Space(12f);

                    if (GUILayout.Button(
                            new GUIContent(
                                "驗證事件",
                                "檢查目前事件的結構、指令語法與 GUID。"),
                            EventToolbarButtonStyle,
                            GUILayout.MinWidth(108f)))
                    {
                        RunCommand(
                            ValidateEditorDocument,
                            document =>
                                $"結構、指令語法與 GUID 均正確：" +
                                $"{document.DisplayName}（{document.DocumentGuid:D}）。");
                    }

                    using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                    {
                        if (GUILayout.Button(
                                new GUIContent(
                                    "強制觸發",
                                    EditorApplication.isPlaying
                                        ? "忽略執行條件，立即在執行中的遊戲裡執行目前編輯內容（含未儲存的變更）。" +
                                          "有其他事件執行中時，排在它們之後。"
                                        : "進入 Play 模式後才能強制觸發。"),
                                EventToolbarButtonStyle,
                                GUILayout.MinWidth(108f)))
                        {
                            ForceTriggerEditorDocument();
                        }
                    }

                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(
                            new GUIContent(
                                "另存新檔…",
                                "將目前事件另存為新的事件檔案。"),
                            EventToolbarButtonStyle,
                            GUILayout.MinWidth(112f)))
                    {
                        SaveAsFromDialog();
                    }
                }
            }
        }

        private void DrawDocumentFields()
        {
            TextAsset documentAsset;
            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawSectionHeader(
                    "事件基本資料",
                    "設定事件名稱、觸發時機與識別資訊。");
                documentAsset = DrawDocumentAssetHeader();

                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.IntField("資料格式版本", session.SchemaVersion);
                }

                DrawDocumentGuid();
                session.DisplayName = EditorGUILayout.TextField(
                    "顯示名稱",
                    session.DisplayName ?? string.Empty);
                DrawTriggerTiming();
                DrawDocumentSaveButton();
            }

            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawEventReferences(documentAsset);
            }

            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawConditionEditor();
            }

            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawCommandsEditor();
            }
        }

        private static void DrawSectionHeader(string title, string description = null)
        {
            EditorGUILayout.LabelField(title, SectionTitleStyle);
            if (!string.IsNullOrWhiteSpace(description))
            {
                EditorGUILayout.LabelField(description, EditorStyles.wordWrappedMiniLabel);
            }

            EditorGUILayout.Space(6f);
        }

        private void DrawDocumentSaveButton()
        {
            if (session == null || !session.IsDirty)
            {
                return;
            }

            Color previousBackgroundColor = GUI.backgroundColor;
            Color previousContentColor = GUI.contentColor;
            GUI.backgroundColor = new Color(1f, 0.3f, 0.22f);
            GUI.contentColor = Color.white;

            GUIContent saveLabel = new GUIContent(
                "儲存變更 *",
                "此遊戲事件有尚未儲存的變更。");
            bool saveClicked = GUILayout.Button(saveLabel, GUILayout.Height(30f));
            GUI.backgroundColor = previousBackgroundColor;
            GUI.contentColor = previousContentColor;
            if (saveClicked)
            {
                SaveCurrentDocument();
            }
        }

        private TextAsset DrawDocumentAssetHeader()
        {
            TextAsset documentAsset =
                AssetDatabase.LoadAssetAtPath<TextAsset>(session.AssetPath);
            GUIStyle fileNameStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 18,
                alignment = TextAnchor.MiddleLeft
            };

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUILayout.Label(
                    Path.GetFileName(session.AssetPath),
                    fileNameStyle,
                    GUILayout.Height(32f));
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(documentAsset == null))
                {
                    if (GUILayout.Button("定位", GUILayout.Width(56f), GUILayout.Height(28f)))
                    {
                        EditorGUIUtility.PingObject(documentAsset);
                    }
                }
            }

            return documentAsset;
        }

        private void DrawEventReferences(TextAsset documentAsset)
        {
            DrawSectionHeader(
                "引用",
                "列出以指令引用目前事件的其他事件，以及引用它的場景物件、Prefab 與資產。");
            DrawCommandReferences();
            EditorGUILayout.Space(8f);
            DrawObjectReferences(documentAsset);
        }

        private void DrawCommandReferences()
        {
            EnsureCommandReferences();
            EditorGUILayout.LabelField(
                $"被其他事件引用（{commandReferences.Count}）",
                EditorStyles.boldLabel);
            foreach (string warning in commandReferenceWarnings)
            {
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            }

            if (commandReferences.Count == 0)
            {
                EditorGUILayout.LabelField(
                    "目前事件目錄中沒有事件以指令引用此事件。",
                    EditorStyles.miniLabel);
                return;
            }

            foreach (GameEventCommandReference reference in commandReferences)
            {
                bool isCurrentEvent = SameAssetPath(reference.AssetPath, session.AssetPath);
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(reference.EventDisplayName, EditorStyles.boldLabel);
                        GUILayout.Label(reference.AssetPath, EditorStyles.miniLabel);
                    }

                    GUILayout.FlexibleSpace();
                    GUILayout.Label(
                        "指令：" + string.Join("、", reference.CommandNames),
                        EditorStyles.miniLabel);
                    using (new EditorGUI.DisabledScope(
                               isCurrentEvent || reference.EventAsset == null))
                    {
                        if (GUILayout.Button(
                                isCurrentEvent ? "目前" : "前往",
                                GUILayout.Width(48f)))
                        {
                            OpenCatalogEvent(reference.EventAsset);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }

        private void DrawObjectReferences(TextAsset documentAsset)
        {
            bool hasResults = projectReferences != null &&
                SameAssetPath(projectReferencesAssetPath, session.AssetPath);
            bool isPlaying = EditorApplication.isPlayingOrWillChangePlaymode;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(
                    hasResults
                        ? $"場景、Prefab 與資產引用（{projectReferences.References.Count}）"
                        : "場景、Prefab 與資產引用",
                    EditorStyles.boldLabel);
                using (new EditorGUI.DisabledScope(documentAsset == null || isPlaying))
                {
                    if (GUILayout.Button(
                            new GUIContent(
                                hasResults ? "重新搜尋" : "搜尋專案",
                                isPlaying
                                    ? "Play 模式中無法搜尋。"
                                    : "搜尋所有場景、Prefab 與資產；未開啟的場景會暫時載入，搜尋完就關閉。"),
                            GUILayout.Width(96f)))
                    {
                        EditorApplication.delayCall += () => SearchProjectReferences(documentAsset);
                    }
                }
            }

            if (!hasResults)
            {
                EditorGUILayout.HelpBox(
                    documentAsset == null
                        ? "事件存檔後才能搜尋場景、Prefab 與資產。"
                        : "按「搜尋專案」找出引用此事件的場景物件、Prefab 與資產。" +
                          "未開啟的場景會暫時載入，搜尋完就關閉。",
                    MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(
                $"搜尋時間：{projectReferencesSearchedAt:HH:mm:ss}",
                EditorStyles.miniLabel);
            foreach (string warning in projectReferences.Warnings)
            {
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            }

            if (projectReferences.References.Count == 0)
            {
                EditorGUILayout.LabelField(
                    "沒有場景、Prefab 或資產引用此事件。",
                    EditorStyles.miniLabel);
                return;
            }

            foreach (IGrouping<string, GameEventObjectReference> group in
                     projectReferences.References.GroupBy(reference => reference.AssetPath))
            {
                EditorGUILayout.LabelField(
                    $"{FormatReferenceSource(group.First().Source)}：{group.Key}",
                    EditorStyles.miniBoldLabel);
                foreach (GameEventObjectReference reference in group)
                {
                    using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                    {
                        GUILayout.Label(
                            new GUIContent(reference.ObjectPath, reference.ObjectPath),
                            EditorStyles.boldLabel);
                        GUILayout.FlexibleSpace();
                        GUILayout.Label(
                            new GUIContent(
                                reference.ComponentTypeName,
                                "欄位：" + reference.PropertyPath),
                            EditorStyles.miniLabel);
                        if (GUILayout.Button("定位", GUILayout.Width(48f)))
                        {
                            EditorApplication.delayCall += () => LocateObjectReference(reference);
                        }
                    }
                }
            }
        }

        private void SearchProjectReferences(TextAsset documentAsset)
        {
            if (this == null || session == null)
            {
                return;
            }

            try
            {
                projectReferences = GameEventReferenceFinder.FindInProject(documentAsset);
                projectReferencesAssetPath = AssetDatabase.GetAssetPath(documentAsset);
                projectReferencesSearchedAt = DateTime.Now;
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }

            Repaint();
        }

        private void LocateObjectReference(GameEventObjectReference reference)
        {
            if (this == null)
            {
                return;
            }

            try
            {
                string error = GameEventReferenceFinder.Locate(reference);
                if (error != null)
                {
                    SetStatus(error, MessageType.Warning);
                }
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }

            Repaint();
        }

        private static string FormatReferenceSource(GameEventObjectReferenceSource source)
        {
            switch (source)
            {
                case GameEventObjectReferenceSource.Scene:
                    return "場景";
                case GameEventObjectReferenceSource.Prefab:
                    return "Prefab";
                case GameEventObjectReferenceSource.Asset:
                    return "資產";
                default:
                    throw new ArgumentOutOfRangeException(nameof(source));
            }
        }

        private void DrawSceneTriggerOverview()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            IReadOnlyList<Component> triggers = FindSceneTriggers(activeScene);
            TextAsset currentEvent = session.HasOpenFile
                ? AssetDatabase.LoadAssetAtPath<TextAsset>(session.AssetPath)
                : null;

            DrawSectionHeader(
                $"本場景 Trigger（{triggers.Count}）",
                "列出本場景所有 Trigger 與各自引用的事件。");
            EditorGUILayout.LabelField(
                activeScene.IsValid()
                    ? $"目前場景：{activeScene.name}"
                    : "目前沒有開啟場景。",
                EditorStyles.miniLabel);

            if (triggers.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "本場景中沒有 Game Event Trigger。",
                    MessageType.Info);
                return;
            }

            foreach (Component trigger in triggers)
            {
                TextAsset eventAsset = GetSceneTriggerEventFile(trigger);
                bool isCurrentEvent =
                    eventAsset != null && eventAsset == currentEvent;
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(GetSceneObjectPath(trigger), EditorStyles.boldLabel);
                        GUILayout.Label(
                            eventAsset == null
                                ? "未掛載事件"
                                : SceneGameEventTriggerEditorBase
                                    .FormatEventLabel(eventAsset),
                            EditorStyles.miniLabel);
                    }

                    GUILayout.FlexibleSpace();
                    GUILayout.Label(
                        GetSceneTriggerKind(trigger),
                        EditorStyles.miniLabel,
                        GUILayout.Width(40f));
                    if (GUILayout.Button("定位", GUILayout.Width(48f)))
                    {
                        LocateSceneTrigger(trigger);
                    }

                    using (new EditorGUI.DisabledScope(
                               eventAsset == null || isCurrentEvent))
                    {
                        if (GUILayout.Button(
                                isCurrentEvent ? "目前" : "前往",
                                GUILayout.Width(48f)))
                        {
                            OpenCatalogEvent(eventAsset);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }

        internal static IReadOnlyList<Component> FindSceneTriggers(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return Array.Empty<Component>();
            }

            return FindAllSceneTriggers()
                .Where(trigger => trigger.gameObject.scene == scene)
                .OrderBy(GetSceneObjectPath, StringComparer.Ordinal)
                .ThenBy(GetSceneTriggerKind, StringComparer.Ordinal)
                .ToList();
        }

        internal static TextAsset GetSceneTriggerEventFile(Component trigger)
        {
            if (trigger is StartGameEventTrigger startTrigger)
            {
                return startTrigger.GameEventFile;
            }

            if (trigger is SceneGameEventTrigger2D trigger2D)
            {
                return trigger2D.GameEventFile;
            }

            if (trigger is SceneGameEventTrigger trigger3D)
            {
                return trigger3D.GameEventFile;
            }

            throw new ArgumentException(
                "Component is not a supported Game Event Trigger.",
                nameof(trigger));
        }

        internal static string GetSceneTriggerKind(Component trigger)
        {
            if (trigger is StartGameEventTrigger)
            {
                return "Start";
            }

            if (trigger is SceneGameEventTrigger2D)
            {
                return "2D";
            }

            if (trigger is SceneGameEventTrigger)
            {
                return "3D";
            }

            throw new ArgumentException(
                "Component is not a supported Game Event Trigger.",
                nameof(trigger));
        }

        private static IEnumerable<Component> FindAllSceneTriggers()
        {
            return UnityEngine.Object
                .FindObjectsByType<StartGameEventTrigger>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None)
                .Cast<Component>()
                .Concat(UnityEngine.Object.FindObjectsByType<SceneGameEventTrigger2D>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None))
                .Concat(UnityEngine.Object.FindObjectsByType<SceneGameEventTrigger>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None));
        }

        private static void LocateSceneTrigger(Component trigger)
        {
            Selection.activeGameObject = trigger.gameObject;
            EditorGUIUtility.PingObject(trigger.gameObject);
            SceneView.lastActiveSceneView?.FrameSelected();
        }

        private static string GetSceneObjectPath(Component component)
        {
            string path = component.gameObject.name;
            Transform parent = component.transform.parent;
            while (parent != null)
            {
                path = parent.name + "/" + path;
                parent = parent.parent;
            }

            return path;
        }

        private void DrawEventCatalogSettings()
        {
            DrawSectionHeader(
                "執行事件目錄",
                "事件目錄同時決定可編輯的事件清單，以及相同觸發時機下的執行順序。");

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.ObjectField(
                    "事件目錄", selectedEventCatalog, typeof(GameEventCatalogAsset), false);

                using (new EditorGUI.DisabledScope(EventCatalogEditor.Catalog == null))
                {
                    if (GUILayout.Button("定位", GUILayout.Width(48f)))
                    {
                        EditorGUIUtility.PingObject(EventCatalogEditor.Catalog);
                    }
                }
            }

            EditorGUILayout.Space();
            TextAsset currentEvent = string.IsNullOrEmpty(session.AssetPath)
                ? null
                : AssetDatabase.LoadAssetAtPath<TextAsset>(session.AssetPath);
            try
            {
                EventCatalogEditor.Draw(currentEvent, OpenCatalogEvent);
            }
            catch (ExitGUIException)
            {
                throw;
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }
        }

        private void DrawCommandCatalogSettings()
        {
            DrawSectionHeader(
                "指令來源範圍",
                "只會掃描下列 asmdef 中提供的指令描述；這些技術名稱需保留原文。");

            IReadOnlyList<string> availableAssemblies =
                EffectCommandAssemblyCatalog.GetFactoryAssemblyNames();
            List<string> selectedAssemblies = selectedEventCatalog.CommandAssemblyNames.ToList();
            bool changed = false;
            foreach (string assemblyName in availableAssemblies)
            {
                bool wasSelected = selectedAssemblies.Contains(assemblyName);
                bool isSelected = EditorGUILayout.ToggleLeft(assemblyName, wasSelected);
                if (isSelected == wasSelected) continue;
                if (isSelected) selectedAssemblies.Add(assemblyName);
                else selectedAssemblies.Remove(assemblyName);
                changed = true;
            }

            if (availableAssemblies.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "找不到包含 IEffectCommandModuleFactory 實作的 asmdef。",
                    MessageType.Warning);
            }

            if (changed)
            {
                Undo.RecordObject(selectedEventCatalog, "Change Game Event Command Assemblies");
                List<string> warnings = new List<string>();
                selectedEventCatalog.SetCommandModules(
                    EffectCommandAssemblyCatalog.GetModuleReferences(
                        selectedAssemblies,
                        warnings));
                EditorUtility.SetDirty(selectedEventCatalog);
                RefreshCatalog(false);
            }

            EditorGUILayout.Space();
            DrawSectionHeader(
                "可用指令",
                "勾選要開放給此事件目錄使用的指令；只有勾選的指令會出現在事件編輯頁。");

            List<string> discoveryWarnings = new List<string>();
            List<EffectCommandDescriptor> registeredCommands =
                EffectCommandAssemblyCatalog.GetDescriptors(
                        selectedEventCatalog.CommandAssemblyNames,
                        discoveryWarnings)
                    .ToList();
            foreach (string warning in discoveryWarnings)
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            if (registeredCommands.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "選取的 asmdef 範圍中找不到任何指令。",
                    MessageType.Warning);
                return;
            }

            List<string> selectedNames = selectedEventCatalog.EnabledCommandNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            HashSet<string> selected =
                new HashSet<string>(selectedNames, StringComparer.Ordinal);
            changed = false;

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("全部啟用", GUILayout.Width(96f)))
                {
                    selectedNames = registeredCommands
                        .Select(command => command.Name)
                        .ToList();
                    selected = new HashSet<string>(selectedNames, StringComparer.Ordinal);
                    changed = true;
                }

                if (GUILayout.Button("全部清除", GUILayout.Width(96f)))
                {
                    selectedNames.Clear();
                    selected.Clear();
                    changed = true;
                }
            }

            foreach (IGrouping<string, EffectCommandDescriptor> group in
                     registeredCommands.GroupBy(command => command.Category ?? string.Empty))
            {
                EditorGUILayout.Space();
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GameEventEditorProjectSettings.instance
                        .TryGetCommandCategoryColor(group.Key, out Color categoryColor))
                    {
                        DrawCategoryColorSwatch(categoryColor);
                    }

                    EditorGUILayout.LabelField(
                        string.IsNullOrWhiteSpace(group.Key)
                            ? "未分類"
                            : group.Key,
                        EditorStyles.miniBoldLabel);
                }
                foreach (EffectCommandDescriptor descriptor in group)
                {
                    bool wasSelected = selected.Contains(descriptor.Name);
                    bool isSelected = EditorGUILayout.ToggleLeft(
                        FormatCommandLabel(descriptor),
                        wasSelected);
                    if (isSelected == wasSelected)
                    {
                        continue;
                    }

                    if (isSelected)
                    {
                        selected.Add(descriptor.Name);
                        selectedNames.Add(descriptor.Name);
                    }
                    else
                    {
                        selected.Remove(descriptor.Name);
                        selectedNames.RemoveAll(name => name == descriptor.Name);
                    }

                    changed = true;
                }
            }

            HashSet<string> registeredNames = new HashSet<string>(
                registeredCommands.Select(command => command.Name),
                StringComparer.Ordinal);
            List<string> missingNames = selectedNames
                .Where(name => !registeredNames.Contains(name))
                .ToList();
            if (missingNames.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("遺失的指令註冊", EditorStyles.miniBoldLabel);
                foreach (string missingName in missingNames)
                {
                    using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                    {
                        EditorGUILayout.LabelField($"遺失／{missingName}");
                        if (GUILayout.Button("移除", GUILayout.Width(72f)))
                        {
                            selectedNames.RemoveAll(name => name == missingName);
                            changed = true;
                        }
                    }
                }
            }

            if (!changed)
            {
                return;
            }

            Undo.RecordObject(selectedEventCatalog, "Change Game Event Commands");
            selectedEventCatalog.SetEnabledCommandNames(selectedNames);
            EditorUtility.SetDirty(selectedEventCatalog);
            RefreshCatalog(false);
            SetStatus(
                $"已更新可用指令，共選取 {selectedNames.Count} 個。",
                MessageType.Info);
        }

        private void DrawEventCatalogSetup()
        {
            EditorGUILayout.Space(24f);
            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawSectionHeader("需要事件目錄", "建立或指定事件目錄後，才能開始編輯遊戲事件。");
                EditorGUILayout.HelpBox(
                    "事件目錄會管理事件清單、執行順序、觸發時機、參數表與可用指令。",
                    MessageType.Warning);

                GameEventCatalogAsset existing = (GameEventCatalogAsset)EditorGUILayout.ObjectField(
                    "使用既有目錄",
                    null,
                    typeof(GameEventCatalogAsset),
                    false);
                if (existing != null)
                {
                    SetEventCatalog(existing);
                    GUIUtility.ExitGUI();
                }

                EditorGUILayout.Space(8f);
                if (GUILayout.Button(
                        "建立事件目錄",
                        GUILayout.Height(34f)))
                {
                    CreateEventCatalog();
                    GUIUtility.ExitGUI();
                }
            }

            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField(
                "建立完成後會自動選取。事件目錄只保存事件編輯與執行所需資料。",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawGameEventDocumentSetup()
        {
            EditorGUILayout.Space(24f);
            using (new EditorGUILayout.VerticalScope(CardStyle))
            {
                DrawSectionHeader("尚未開啟遊戲事件", "建立新事件，或開啟既有的 .gameevent.json 檔案。");
                EditorGUILayout.HelpBox(
                    "開啟事件後，即可設定觸發時機、執行條件與指令。",
                    MessageType.Info);

                if (GUILayout.Button("建立新事件", GUILayout.Height(34f)))
                {
                    if (CreateNewDocumentFile())
                    {
                        GUIUtility.ExitGUI();
                    }
                }

                if (GUILayout.Button("開啟既有事件", GUILayout.Height(30f)))
                {
                    LoadFromDialog();
                    if (session.HasOpenFile)
                    {
                        GUIUtility.ExitGUI();
                    }
                }
            }
        }

        private bool CreateNewDocumentFile()
        {
            string selectedPath = EditorUtility.SaveFilePanelInProject(
                "建立遊戲事件",
                "NewGameEvent.gameevent",
                "json",
                "在 Assets/ 下建立並開啟遊戲事件檔案。");
            if (string.IsNullOrEmpty(selectedPath))
            {
                return false;
            }

            selectedPath = EnsureGameEventExtension(selectedPath);
            if (AssetDatabase.LoadMainAssetAtPath(selectedPath) != null)
            {
                SetStatus(
                    $"路徑「{selectedPath}」已存在遊戲事件，請改用其他檔名。",
                    MessageType.Error);
                return false;
            }

            try
            {
                GameEventCatalogAsset eventCatalog =
                    GetOrCreateEventCatalogForNewEvent(selectedPath);
                GameEventEditorSession created = new GameEventEditorSession();
                created.NewDocument();
                created.SaveDocument(selectedPath);
                TextAsset createdAsset =
                    AssetDatabase.LoadAssetAtPath<TextAsset>(selectedPath);
                if (createdAsset == null)
                {
                    throw new InvalidOperationException(
                        $"無法載入剛建立的遊戲事件：{selectedPath}");
                }

                EventCatalogEditor.SetCatalog(eventCatalog);
                EventCatalogEditor.AddEvent(createdAsset);

                session = created;
                selectedTab = EditorTab.GameEvent;
                RefreshConditionDrafts();
                RefreshCommandDrafts();
                EventCatalogEditor.Refresh();
                Selection.activeObject = createdAsset;
                SetStatus(
                    $"已建立、加入目錄並開啟：{selectedPath}",
                    MessageType.Info);
                SyncUnsavedState();
                return true;
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
                return false;
            }
        }

        private GameEventCatalogAsset GetOrCreateEventCatalogForNewEvent(
            string eventAssetPath)
        {
            GameEventCatalogAsset eventCatalog = GetSelectedEventCatalog();
            if (eventCatalog != null)
            {
                return eventCatalog;
            }

            string catalogPath = GetDefaultEventCatalogPath(eventAssetPath);
            UnityEngine.Object existingAsset =
                AssetDatabase.LoadMainAssetAtPath(catalogPath);
            if (existingAsset != null && !(existingAsset is GameEventCatalogAsset))
            {
                throw new InvalidOperationException(
                    $"無法建立事件目錄，因為「{catalogPath}」已被其他資產類型使用。");
            }

            eventCatalog = existingAsset as GameEventCatalogAsset;
            if (eventCatalog == null)
            {
                eventCatalog = CreateInstance<GameEventCatalogAsset>();
                AssetDatabase.CreateAsset(eventCatalog, catalogPath);
                AssetDatabase.SaveAssets();
            }

            SetEventCatalog(eventCatalog);
            return eventCatalog;
        }

        internal static string GetDefaultEventCatalogPath(string eventAssetPath)
        {
            string directory = Path.GetDirectoryName(eventAssetPath)
                ?.Replace('\\', '/');
            if (string.IsNullOrEmpty(directory))
            {
                throw new ArgumentException(
                    "遊戲事件資產必須位於資料夾內。",
                    nameof(eventAssetPath));
            }

            return directory + "/GameEventCatalog.asset";
        }

        private void DrawEventCatalogSelector()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GameEventCatalogAsset selected =
                    (GameEventCatalogAsset)EditorGUILayout.ObjectField(
                    "事件目錄",
                    selectedEventCatalog,
                    typeof(GameEventCatalogAsset),
                    false);
                if (selected != selectedEventCatalog)
                {
                    SetEventCatalog(selected);
                }

                if (GUILayout.Button("建立新的", GUILayout.Width(92f)))
                {
                    CreateEventCatalog();
                    GUIUtility.ExitGUI();
                }

                using (new EditorGUI.DisabledScope(selectedEventCatalog == null))
                {
                    if (GUILayout.Button("定位", GUILayout.Width(48f)))
                    {
                        EditorGUIUtility.PingObject(selectedEventCatalog);
                    }
                }

                if (GUILayout.Button(
                        new GUIContent(
                            "重新整理快取",
                            "匯入磁碟上的變更，重新讀取事件目錄、參數表、指令與選項來源，" +
                            "並清除專案引用的搜尋結果。未儲存的參數表不會被重新讀取。"),
                        GUILayout.Width(100f)))
                {
                    // 重新整理可能關閉已被刪除的事件；延到下一次 Layout 才套用，理由同
                    // RequestProjectAssetsRefresh。
                    allCachesRefreshPending = true;
                    Repaint();
                }

                if (GUILayout.Button("偏好設定…", GUILayout.Width(88f)))
                {
                    SettingsService.OpenProjectSettings(
                        GameEventEditorPreferencesProvider.SettingsPath);
                }
            }
        }

        private void SetEventCatalog(GameEventCatalogAsset selected)
        {
            try
            {
                if (selected != selectedEventCatalog &&
                    ParameterWorkspace.HasUnsavedChanges)
                {
                    int choice = EditorUtility.DisplayDialogComplex(
                        "參數表有尚未儲存的變更",
                        "切換事件目錄會離開目前的參數表 workspace。",
                        "全部儲存並切換",
                        "取消",
                        "捨棄並切換");
                    if (choice == 1)
                    {
                        return;
                    }

                    if (choice == 0 && !SaveAllParameterTables())
                    {
                        return;
                    }

                    if (choice == 2)
                    {
                        ParameterWorkspace.ReloadAll();
                    }
                }

                GameEventEditorProjectSettings.instance.SetEventCatalog(selected);
                selectedEventCatalog = selected;
                LoadParameterTableSettings();
                ParameterWorkspace.Bind(selectedParameterTables);
                EventCatalogEditor.SetCatalog(selected);
                RefreshCatalog(false);
                SetStatus(
                    selected == null
                        ? "已清除事件目錄選擇。"
                        : $"已選擇事件目錄：{AssetDatabase.GetAssetPath(selected)}",
                    MessageType.Info);
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }
        }

        private void CreateEventCatalog()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "建立事件目錄",
                "GameEventCatalog",
                "asset",
                "在 Assets/ 下建立執行時使用的事件目錄。");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                GameEventCatalogAsset created =
                    CreateInstance<GameEventCatalogAsset>();
                AssetDatabase.CreateAsset(created, path);
                AssetDatabase.SaveAssets();
                SetEventCatalog(created);
                Selection.activeObject = created;
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }
        }

        private void OpenCatalogEvent(TextAsset eventAsset)
        {
            if (eventAsset == null || !ConfirmDiscardChanges())
            {
                return;
            }

            bool loaded = RunCommand(
                () =>
                {
                    session.LoadDocument(AssetDatabase.GetAssetPath(eventAsset));
                    return session.ValidateDocument();
                },
                document => $"已從目錄開啟：{document.DisplayName}。");
            if (!loaded)
            {
                return;
            }

            RefreshCatalog(false);
            RefreshConditionDrafts();
            RefreshCommandDrafts();
            selectedTab = EditorTab.GameEvent;
        }

        private void DrawDocumentGuid()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextField("事件 GUID", session.DocumentGuid ?? string.Empty);
                }

                if (GUILayout.Button("複製", GUILayout.Width(52f)))
                {
                    EditorGUIUtility.systemCopyBuffer = session.DocumentGuid ?? string.Empty;
                    SetStatus("已複製事件 GUID。", MessageType.Info);
                }

                if (GUILayout.Button("重新產生", GUILayout.Width(82f)) &&
                    EditorUtility.DisplayDialog(
                        "要重新產生事件 GUID 嗎？",
                        "目前引用此 GUID 的資料將無法再識別這份事件。",
                        "重新產生",
                        "取消"))
                {
                    session.RegenerateDocumentGuid();
                    SetStatus("已重新產生事件 GUID。", MessageType.Warning);
                }
            }
        }

        private void DrawParameterTableSettings()
        {
            if (selectedParameterTables == null)
            {
                LoadParameterTableSettings();
                ParameterWorkspace.Bind(selectedParameterTables);
            }

            DrawParameterWorkspaceToolbar();
            DrawDirtyParameterSaveBanner();
            EditorGUILayout.Space();
            DrawParameterFolders();

            EditorGUILayout.Space();
            int selectedCount = selectedParameterTables.Count(table => table != null);
            parameterTablesFoldout = EditorGUILayout.Foldout(
                parameterTablesFoldout,
                $"管理參數表來源（{selectedCount}）",
                true);
            if (parameterTablesFoldout)
            {
                EditorGUILayout.HelpBox(
                    "只有此處選取的參數表會出現在條件與參數鍵選項中。" +
                    "可建立新表或加入既有表。",
                    MessageType.Info);

                int removeIndex = -1;
                for (int index = 0; index < selectedParameterTables.Count; index++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        TextAsset current = selectedParameterTables[index];
                        TextAsset selected = (TextAsset)EditorGUILayout.ObjectField(
                            $"參數表 {index + 1}",
                            current,
                            typeof(TextAsset),
                            false);
                        if (selected != current)
                        {
                            TrySetParameterTable(index, selected);
                        }

                        if (GUILayout.Button("×", GUILayout.Width(28f)))
                        {
                            removeIndex = index;
                        }
                    }
                }

                if (removeIndex >= 0)
                {
                    RemoveParameterTableAt(removeIndex);
                }

                using (new EditorGUI.DisabledScope(selectedEventCatalog == null))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("＋ 建立新參數表", GUILayout.Width(160f)))
                    {
                        CreateParameterTableFromDialog();
                    }

                    if (GUILayout.Button("＋ 加入既有參數表", GUILayout.Width(170f)))
                    {
                        selectedParameterTables.Add(null);
                    }
                }

                if (selectedCount == 0)
                {
                    EditorGUILayout.HelpBox(
                        selectedEventCatalog == null
                            ? "請先選擇或建立事件目錄，再加入參數表。"
                            : "目前未選取參數表；專案與範例資料不會自動載入。",
                        MessageType.Warning);
                }
            }
        }

        private void DrawParameterWorkspaceToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label(
                    $"參數表 Folder（{ParameterWorkspace.Sessions.Count}／" +
                    $"{ParameterWorkspace.Sessions.Sum(item => item.Editor.ParameterCount)} 個參數）",
                    EditorStyles.miniLabel,
                    GUILayout.MinWidth(220f));

                Rect createRect = GUILayoutUtility.GetRect(
                    new GUIContent("＋ 新增參數"),
                    EditorStyles.toolbarButton,
                    GUILayout.Width(100f));
                if (GUI.Button(createRect, "＋ 新增參數", EditorStyles.toolbarButton))
                {
                    ShowCreateParameterPopup(
                        createRect,
                        AllParameterTypes,
                        key => SetStatus($"已新增參數「{key}」（尚未儲存）。", MessageType.Info));
                }

                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(ParameterWorkspace.Sessions.Count == 0))
                {
                    if (GUILayout.Button("全部重新載入", EditorStyles.toolbarButton) &&
                        (!ParameterWorkspace.HasUnsavedChanges ||
                        EditorUtility.DisplayDialog(
                            "要捨棄所有參數表變更嗎？",
                            "尚未儲存的參數表變更會全部遺失。",
                            "捨棄並重新載入",
                            "取消")))
                    {
                        ParameterWorkspace.ReloadAll();
                        RefreshCatalog(false);
                    }
                }
            }
        }

        private void DrawDirtyParameterSaveBanner()
        {
            if (!ParameterWorkspace.HasUnsavedChanges)
            {
                return;
            }

            Color previousBackgroundColor = GUI.backgroundColor;
            GUI.backgroundColor = new Color(1f, 0.38f, 0.08f);
            bool saveClicked = GUILayout.Button(
                new GUIContent(
                    $"全部儲存（{ParameterWorkspace.DirtyCount} 張參數表尚未儲存）",
                    "儲存所有尚未儲存的參數表，並重新整理事件選項。"),
                ProminentSaveButtonStyle,
                GUILayout.ExpandWidth(true));
            GUI.backgroundColor = previousBackgroundColor;

            if (saveClicked)
            {
                SaveAllParameterTables();
            }
        }

        private void DrawParameterFolders()
        {
            DrawSectionHeader(
                "參數表",
                "展開 Folder 可查看參數在目前事件目錄中的引用，" +
                "也能同時展開多張表編輯。");
            ReferenceCheckPanel.Draw();
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                ParameterWorkspace.OverviewSearchText =
                    GUILayout.TextField(
                        ParameterWorkspace.OverviewSearchText,
                        GUI.skin.FindStyle("ToolbarSearchTextField") ??
                        EditorStyles.toolbarTextField);
                if (!string.IsNullOrEmpty(ParameterWorkspace.OverviewSearchText) &&
                    GUILayout.Button("清除", EditorStyles.toolbarButton, GUILayout.Width(44f)))
                {
                    ParameterWorkspace.OverviewSearchText = string.Empty;
                    GUI.FocusControl(null);
                }
            }

            IReadOnlyList<ParameterAuthoringEntry> entries =
                ParameterWorkspace.BuildEntries(out IReadOnlyList<string> errors);
            foreach (string workspaceError in errors)
            {
                EditorGUILayout.HelpBox(workspaceError, MessageType.Error);
            }

            EnsureParameterUsageIndex();
            foreach (string warning in parameterUsageIndex.Warnings)
            {
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            }

            string[] terms = ParameterWorkspace.OverviewSearchText
                .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            int visibleTableCount = 0;
            foreach (ParameterTableWorkspace.Session tableSession in
                     ParameterWorkspace.Sessions)
            {
                ParameterAuthoringEntry[] tableEntries = entries
                    .Where(entry => string.Equals(
                        entry.AssetPath,
                        tableSession.AssetPath,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                bool tableMatches = terms.Length == 0 || terms.All(term =>
                    ContainsSearchTerm(tableSession.Editor.TableDisplayName, term) ||
                    ContainsSearchTerm(tableSession.AssetPath, term));
                ParameterAuthoringEntry[] visibleEntries = tableMatches
                    ? tableEntries
                    : tableEntries.Where(entry =>
                        MatchesParameterSearch(entry, terms)).ToArray();
                if (!tableMatches && visibleEntries.Length == 0)
                {
                    continue;
                }

                visibleTableCount++;
                if (terms.Length > 0)
                {
                    tableSession.Expanded = true;
                }

                string folderLabel =
                    (tableSession.Editor.IsDirty ? "* " : string.Empty) +
                    tableSession.Editor.TableDisplayName +
                    $"（{tableSession.Editor.ParameterCount}）";
                tableSession.Expanded = EditorGUILayout.BeginFoldoutHeaderGroup(
                    tableSession.Expanded,
                    folderLabel);
                if (tableSession.Expanded)
                {
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        EditorGUILayout.LabelField(
                            tableSession.AssetPath,
                            EditorStyles.miniLabel);
                        HashSet<string> visibleKeys = new HashSet<string>(
                            visibleEntries.Select(entry => entry.Definition.Key),
                            StringComparer.Ordinal);
                        tableSession.PruneReferenceExpansion(
                            tableEntries.Select(entry => entry.Definition.Key));
                        tableSession.Editor.Draw(
                            key => tableMatches || visibleKeys.Contains(key),
                            key => DrawParameterReferenceCell(tableSession, key),
                            key => DrawParameterReferenceDetails(tableSession, key),
                            ShowRenameParameterPopup);
                    }
                }

                EditorGUILayout.EndFoldoutHeaderGroup();
                EditorGUILayout.Space(2f);
            }

            if (visibleTableCount == 0)
            {
                EditorGUILayout.HelpBox(
                    entries.Count == 0
                        ? "目前沒有參數。"
                        : "找不到符合搜尋條件的參數。",
                    MessageType.Info);
            }
        }

        private void DrawParameterReferenceCell(
            ParameterTableWorkspace.Session tableSession,
            string parameterKey)
        {
            IReadOnlyList<GameEventParameterReference> references =
                parameterUsageIndex.Find(parameterKey);
            bool expanded = tableSession.IsReferenceExpanded(parameterKey);
            GUIContent content = new GUIContent(
                (expanded ? "▼ " : "▶ ") + references.Count,
                references.Count == 0
                    ? "沒有事件引用此參數。"
                    : $"有 {references.Count} 個事件引用此參數。");
            if (GUILayout.Button(content, EditorStyles.miniButton))
            {
                tableSession.SetReferenceExpanded(parameterKey, !expanded);
            }
        }

        private void ShowRenameParameterPopup(string parameterKey, Rect anchor)
        {
            PopupWindow.Show(
                anchor,
                new RenameParameterPopupContent(
                    parameterKey,
                    newKey => RenameParameterKey(oldKey: parameterKey, newKey: newKey)));
            GUIUtility.ExitGUI();
        }

        /// <returns>錯誤訊息；成功時為 null。</returns>
        private string RenameParameterKey(string oldKey, string newKey)
        {
            newKey = (newKey ?? string.Empty).Trim();
            if (string.Equals(oldKey, newKey, StringComparison.Ordinal))
            {
                return "新的參數鍵與原本相同。";
            }

            if (!GameEventParameterRenamer.IsValidKey(newKey))
            {
                return "參數鍵只能使用英文字母、數字、底線與點，且不能以數字開頭。";
            }

            if (session != null && session.IsDirty)
            {
                return "目前開啟的事件有未儲存的變更，請先儲存或捨棄再改名。";
            }

            ParameterTableWorkspace.Session table = ParameterWorkspace.Sessions
                .FirstOrDefault(item => item.Editor.ContainsKey(oldKey));
            if (table == null)
            {
                return $"找不到參數鍵「{oldKey}」。";
            }

            if (table.Editor.IsDirty)
            {
                return "參數表有未儲存的變更，請先儲存再改名。";
            }

            ParameterTableWorkspace.Session duplicate = ParameterWorkspace.Sessions
                .FirstOrDefault(item => item.Editor.ContainsKey(newKey));
            if (duplicate != null)
            {
                return $"參數鍵「{newKey}」已存在於「{duplicate.Editor.TableDisplayName}」。";
            }

            IReadOnlyList<GameEventRewrite> rewrites;
            try
            {
                rewrites = GameEventParameterRenamer.Plan(
                    selectedEventCatalog,
                    EffectCommandAssemblyCatalog.GetDescriptors(
                        selectedEventCatalog == null
                            ? Array.Empty<string>()
                            : selectedEventCatalog.CommandAssemblyNames,
                        warnings: null),
                    oldKey: oldKey,
                    newKey: newKey);
            }
            catch (Exception exception)
            {
                return exception.Message;
            }

            IReadOnlyList<string> changedAssets;
            try
            {
                table.Editor.RenameKey(oldKey: oldKey, newKey: newKey);
                table.Editor.SaveTable(table.AssetPath);
                GameEventParameterRenamer.Write(rewrites);
                changedAssets = GameEventParameterRenamer.RenameInScenesAndPrefabs(
                    oldKey: oldKey,
                    newKey: newKey);
            }
            catch (Exception exception)
            {
                if (table.Editor.IsDirty)
                {
                    table.Editor.Reload();
                }

                RefreshCatalog(false);
                return "改名途中失敗，可能只完成部分檔案，請檢查 git 變更：" + exception.Message;
            }

            table.SetReferenceExpanded(oldKey, false);
            if (session != null && session.HasOpenFile &&
                rewrites.Any(rewrite => SameAssetPath(rewrite.AssetPath, session.AssetPath)))
            {
                session.LoadDocument(session.AssetPath);
                RefreshConditionDrafts();
                RefreshCommandDrafts();
            }

            RefreshCatalog(false);
            SyncUnsavedState();

            string message = $"已將「{oldKey}」改名為「{newKey}」，並更新 {rewrites.Count} 個事件。";
            if (changedAssets.Count > 0)
            {
                message += "\n已改寫場景／prefab 中的公式：\n" + string.Join("\n", changedAssets);
            }

            IReadOnlyList<string> otherAssets = FindAssetsMentioningKey(oldKey);
            if (otherAssets.Count > 0)
            {
                SetStatus(
                    message + "\n以下資產的欄位值仍是舊參數鍵（非公式，未自動改寫），需手動更新：\n" +
                    string.Join("\n", otherAssets),
                    MessageType.Warning);
            }
            else
            {
                SetStatus(message, MessageType.Info);
            }

            Repaint();
            return null;
        }

        /// <summary>
        /// Inspector 上以字串填寫的參數鍵（例如 ParameterStateBinder）不在事件裡，
        /// 改名不會自動改寫，只找出整個欄位值等於舊鍵的資產提醒使用者。
        /// </summary>
        private static IReadOnlyList<string> FindAssetsMentioningKey(string key)
        {
            Regex fieldValue = new Regex(
                @"^\s*-?\s*\w+:\s*" + Regex.Escape(key) + @"\s*$",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            return AssetDatabase.FindAssets("t:Scene t:Prefab t:ScriptableObject", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                .Where(path =>
                {
                    try
                    {
                        return fieldValue.IsMatch(File.ReadAllText(path));
                    }
                    catch (IOException)
                    {
                        return false;
                    }
                })
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
        }

        private void DrawParameterReferenceDetails(
            ParameterTableWorkspace.Session tableSession,
            string parameterKey)
        {
            if (!tableSession.IsReferenceExpanded(parameterKey))
            {
                return;
            }

            IReadOnlyList<GameEventParameterReference> references =
                parameterUsageIndex.Find(parameterKey);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(32f);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (references.Count == 0)
                    {
                        EditorGUILayout.LabelField(
                            "未被目前事件目錄中的事件引用。",
                            EditorStyles.miniLabel);
                        return;
                    }

                    foreach (GameEventParameterReference reference in references)
                    {
                        GUIContent label = new GUIContent(
                            $"{reference.EventDisplayName}  【{reference.FormatUsage()}】",
                            reference.AssetPath);
                        if (GUILayout.Button(label, EditorStyles.miniButton))
                        {
                            OpenParameterReference(reference);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }

        private void CreateParameterTableFromDialog()
        {
            string selectedPath = EditorUtility.SaveFilePanelInProject(
                "建立參數表",
                "NewParameterTable.parameters",
                "json",
                "在 Assets/ 下建立參數表 JSON。");
            if (string.IsNullOrEmpty(selectedPath))
            {
                return;
            }

            CreateParameterTableAtPath(EnsureParameterTableExtension(selectedPath));
        }

        internal bool CreateParameterTableAtPath(string assetPath)
        {
            try
            {
                if (selectedParameterTables == null)
                {
                    LoadParameterTableSettings();
                }

                ParameterTableEditorPanel newEditor = new ParameterTableEditorPanel();
                newEditor.NewTable();
                newEditor.SaveTable(assetPath);

                TextAsset created = AssetDatabase.LoadAssetAtPath<TextAsset>(
                    assetPath);
                if (created == null)
                {
                    throw new InvalidOperationException(
                        $"無法載入剛建立的參數表：{assetPath}");
                }

                bool alreadySelected = selectedParameterTables.Any(
                    table => table != null && string.Equals(
                        AssetDatabase.GetAssetPath(table),
                        assetPath,
                        StringComparison.OrdinalIgnoreCase));
                int emptyIndex = selectedParameterTables.FindIndex(table => table == null);
                if (alreadySelected)
                {
                    if (emptyIndex >= 0)
                    {
                        selectedParameterTables.RemoveAt(emptyIndex);
                    }
                }
                else if (emptyIndex >= 0)
                {
                    selectedParameterTables[emptyIndex] = created;
                }
                else
                {
                    selectedParameterTables.Add(created);
                }

                SaveParameterTableSettings();
                ParameterWorkspace.Bind(selectedParameterTables);
                ParameterWorkspace.Expand(assetPath);
                SetStatus(
                    $"已建立並開啟參數表：{assetPath}",
                    MessageType.Info);
                SyncUnsavedState();
                return true;
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
                SyncUnsavedState();
                return false;
            }
        }

        internal static string EnsureParameterTableExtension(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath) ||
                assetPath.EndsWith(".parameters.json", StringComparison.OrdinalIgnoreCase))
            {
                return assetPath;
            }

            return assetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? assetPath.Substring(0, assetPath.Length - ".json".Length) +
                    ".parameters.json"
                : assetPath + ".parameters.json";
        }

        private void TrySetParameterTable(int index, TextAsset selected)
        {
            if (selected != null)
            {
                string path = AssetDatabase.GetAssetPath(selected);
                if (!path.EndsWith(".parameters.json", StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus(
                        $"「{path}」不是 .parameters.json 資產。",
                        MessageType.Error);
                    return;
                }

                for (int tableIndex = 0;
                     tableIndex < selectedParameterTables.Count;
                     tableIndex++)
                {
                    if (tableIndex != index && selectedParameterTables[tableIndex] == selected)
                    {
                        SetStatus(
                            $"參數表「{path}」已經選取。",
                            MessageType.Error);
                        return;
                    }
                }
            }

            TextAsset current = selectedParameterTables[index];
            string currentPath = current == null ? null : AssetDatabase.GetAssetPath(current);
            if (ParameterWorkspace.IsDirty(currentPath) &&
                !ConfirmDiscardParameterTable(currentPath))
            {
                return;
            }

            selectedParameterTables[index] = selected;
            SaveParameterTableSettings();
        }

        private void RemoveParameterTableAt(int index)
        {
            TextAsset current = selectedParameterTables[index];
            string currentPath = current == null ? null : AssetDatabase.GetAssetPath(current);
            if (ParameterWorkspace.IsDirty(currentPath) &&
                !ConfirmDiscardParameterTable(currentPath))
            {
                return;
            }

            selectedParameterTables.RemoveAt(index);
            SaveParameterTableSettings();
        }

        private bool ConfirmDiscardParameterTable(string assetPath)
        {
            if (!ParameterWorkspace.TryGetSession(
                    assetPath,
                    out ParameterTableWorkspace.Session session) ||
                !session.Editor.IsDirty)
            {
                return true;
            }

            return EditorUtility.DisplayDialog(
                "參數表尚未儲存",
                $"要捨棄「{session.Editor.TableDisplayName}」尚未儲存的變更嗎？",
                "捨棄變更",
                "取消");
        }

        private bool SaveAllParameterTables()
        {
            try
            {
                int dirtyCount = ParameterWorkspace.DirtyCount;
                ParameterWorkspace.SaveAll();
                RefreshCatalog(false);
                SetStatus(
                    $"已儲存 {dirtyCount} 張參數表並重新整理事件選項。",
                    MessageType.Info);
                SyncUnsavedState();
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogError($"參數表儲存失敗：\n{exception.Message}");
                SetStatus(exception.Message, MessageType.Error);
                SyncUnsavedState();
                return false;
            }
        }

        private void LoadEventCatalogSettings()
        {
            selectedEventCatalog =
                GameEventEditorProjectSettings.instance.LoadEventCatalog();
        }

        private GameEventCatalogAsset GetSelectedEventCatalog()
        {
            return selectedEventCatalog;
        }

        private void LoadParameterTableSettings()
        {
            selectedParameterTables = selectedEventCatalog != null
                ? new List<TextAsset>(selectedEventCatalog.ParameterTables)
                : new List<TextAsset>();
        }

        private void SaveParameterTableSettings()
        {
            try
            {
                if (selectedEventCatalog == null)
                    throw new InvalidOperationException("請先選擇事件目錄。");
                Undo.RecordObject(selectedEventCatalog, "Change Game Event Parameter Tables");
                selectedEventCatalog.SetParameterTables(
                    selectedParameterTables.Where(table => table != null));
                EditorUtility.SetDirty(selectedEventCatalog);
                ParameterWorkspace.Bind(selectedParameterTables);
                RefreshCatalog(true);
            }
            catch (Exception exception)
            {
                SetStatus(exception.Message, MessageType.Error);
            }
        }

        private void DrawTriggerTimingSettings()
        {
            DrawSectionHeader(
                "觸發時機",
                "管理可供事件選擇的觸發契約；修改名稱不會自動更新既有事件。");
            EditorGUILayout.HelpBox(
                "可在此新增、重新命名或移除觸發時機。請避免建立重複名稱。",
                MessageType.Info);

            List<string> values = selectedEventCatalog.TriggerTimings.ToList();
            bool changed = false;
            int removeIndex = -1;
            for (int index = 0; index < values.Count; index++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string edited = EditorGUILayout.TextField($"時機 {index + 1}", values[index]);
                    if (!string.Equals(edited, values[index], StringComparison.Ordinal))
                    {
                        values[index] = edited;
                        changed = true;
                    }

                    if (GUILayout.Button("×", GUILayout.Width(28f)))
                        removeIndex = index;
                }
            }

            if (removeIndex >= 0)
            {
                values.RemoveAt(removeIndex);
                changed = true;
            }

            if (GUILayout.Button("＋ 新增觸發時機", GUILayout.Width(170f), GUILayout.Height(28f)))
            {
                values.Add("NewTiming");
                changed = true;
            }

            IEnumerable<string> normalized = values
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrEmpty(value));
            if (normalized.Count() != normalized.Distinct(StringComparer.Ordinal).Count())
            {
                EditorGUILayout.HelpBox(
                    "觸發時機名稱不可重複；儲存時會忽略重複項目。",
                    MessageType.Warning);
            }

            if (!changed) return;
            Undo.RecordObject(selectedEventCatalog, "Change Game Event Trigger Timings");
            selectedEventCatalog.SetTriggerTimings(values);
            EditorUtility.SetDirty(selectedEventCatalog);
            RefreshCatalog(false);
        }

        private void DrawTriggerTiming()
        {
            EnsureCatalog();
            List<string> values = new List<string> { string.Empty };
            values.AddRange(catalog.TriggerTimings.Where(value => !string.IsNullOrWhiteSpace(value)));
            bool currentTimingIsUnconfigured =
                !string.IsNullOrWhiteSpace(session.TriggerTiming) &&
                !values.Contains(session.TriggerTiming);
            if (currentTimingIsUnconfigured)
            {
                values.Add(session.TriggerTiming);
            }

            string[] labels = values
                .Select(value => string.IsNullOrEmpty(value)
                    ? "由場景直接觸發（無指定時機）"
                    : value)
                .ToArray();
            int selectedIndex = Math.Max(0, values.IndexOf(session.TriggerTiming ?? string.Empty));
            int newIndex = EditorGUILayout.Popup("觸發時機", selectedIndex, labels);
            session.TriggerTiming = values[newIndex];
            if (!string.IsNullOrWhiteSpace(session.TriggerTiming) &&
                !catalog.TriggerTimings.Contains(session.TriggerTiming))
            {
                EditorGUILayout.HelpBox(
                    $"此事件使用「{session.TriggerTiming}」，但事件目錄中尚未設定這個觸發時機。",
                    MessageType.Warning);
            }
        }

        private void DrawConditionEditor()
        {
            EnsureCatalog();
            if (conditionRoot == null)
            {
                RefreshConditionDrafts();
            }

            DrawSectionHeader(
                "執行條件",
                "只有條件成立時才會執行下方指令；沒有條件代表永遠執行。");

            if (!string.IsNullOrEmpty(conditionEditorError))
            {
                EditorGUILayout.HelpBox(
                    "此事件使用了結構化編輯器不支援的條件語法。原始條件仍會保留；" +
                    "若要改用圖形介面編輯，請先清除並重建。",
                    MessageType.Error);
                if (GUILayout.Button("清除並重建", GUILayout.Width(130f)))
                {
                    conditionRoot = new GameEventConditionGroupDraft();
                    conditionEditorError = null;
                    session.Condition = string.Empty;
                }

                return;
            }

            ParameterAuthoringEntry[] conditionParameters = catalog.ParameterEntries
                .Where(entry => GameEventConditionGui.IsSupportedParameterType(
                    entry.Definition.Type))
                .ToArray();
            ConditionSetupState setupState = GetConditionSetupState(
                selectedParameterTables != null &&
                selectedParameterTables.Any(table => table != null),
                conditionParameters.Length);
            if (conditionParameters.Length == 0)
            {
                if (conditionRoot.Children.Count == 0)
                {
                    EditorGUILayout.LabelField("永遠執行。", EditorStyles.miniLabel);
                    if (GUILayout.Button(
                            setupState == ConditionSetupState.SelectParameterTable
                                ? "先選擇參數表，才能新增條件"
                                : "先新增布林或數值參數，才能建立條件",
                            GUILayout.Height(28f)))
                    {
                        selectedTab = EditorTab.ParameterTables;
                        parameterTablesFoldout = true;
                        parameterTableScrollPosition = Vector2.zero;
                        GUI.FocusControl(null);
                    }
                }
                else
                {
                    EditorGUILayout.HelpBox(
                        "條件引用的參數不在目前選取的參數表中。",
                        MessageType.Error);
                    if (GUILayout.Button("清除條件", GUILayout.Width(130f)))
                    {
                        conditionRoot = new GameEventConditionGroupDraft();
                        session.Condition = string.Empty;
                    }
                }

                return;
            }

            bool changed = GameEventConditionGui.DrawGroup(
                conditionRoot,
                conditionParameters,
                () => catalog,
                true,
                "沒有條件，事件會永遠執行。",
                ShowCreateParameterPopup,
                OnConditionEditorChanged,
                out bool _);
            if (changed)
            {
                session.Condition = GameEventConditionDraftCodec.Serialize(conditionRoot);
            }
        }

        internal static ConditionSetupState GetConditionSetupState(
            bool hasSelectedParameterTable,
            int conditionParameterCount)
        {
            return conditionParameterCount > 0
                ? ConditionSetupState.Ready
                : hasSelectedParameterTable
                    ? ConditionSetupState.AddConditionParameter
                    : ConditionSetupState.SelectParameterTable;
        }

        private void OnConditionEditorChanged()
        {
            session.Condition = GameEventConditionDraftCodec.Serialize(conditionRoot);
            Repaint();
        }

        private void DrawCommandsEditor()
        {
            EnsureCatalog();
            DrawSectionHeader(
                $"執行指令（{commandDrafts.Count}）",
                "指令會依照由上到下的順序執行；欄位中的英文 ID 是實際儲存值。");
            if (catalog.Commands.All(command =>
                    GameEventControlFlow.IsControlFlowCommand(command.Name)))
            {
                EditorGUILayout.HelpBox(
                    "目前的事件目錄尚未啟用任何指令。",
                    MessageType.Warning);
                if (GUILayout.Button("前往設定可用指令", GUILayout.Height(30f)))
                {
                    selectedTab = EditorTab.Commands;
                }
                return;
            }

            int removeIndex = -1;
            int insertIndex = -1;
            int duplicateIndex = -1;
            // 拖曳用的 control ID 必須在每個 GUI 事件中以相同順序取得，所以在迴圈前取一次。
            int dragControlId = GUIUtility.GetControlID(CommandDragHint, FocusType.Passive);
            if (Event.current.type == EventType.Repaint)
            {
                commandRowRects.Clear();
            }

            GameEventCommandStructure structure = GameEventControlFlow.Analyze(
                commandDrafts.Select(item => item.Name ?? string.Empty).ToArray());
            // 結構正確時，每組 If…Else…End If 包在同一個外框裡；
            // 結構有誤時無法配對，退回只用縮排線顯示。
            bool drawGroups = structure.IsValid;
            Stack<bool> openGroups = new Stack<bool>();
            for (int index = 0; index < commandDrafts.Count; index++)
            {
                GameEventCommandDraft draft = commandDrafts[index];
                bool isKnownCommand = catalog.TryGetCommand(
                    draft.Name,
                    out EffectCommandDescriptor descriptor);
                bool isControlFlow = GameEventControlFlow.IsControlFlowCommand(draft.Name);
                Color categoryColor = default;
                bool hasCategoryColor = isKnownCommand &&
                    GameEventEditorProjectSettings.instance
                        .TryGetCommandCategoryColor(
                            descriptor.Category,
                            out categoryColor);
                int depth = structure.GetDepth(index);
                bool isGroupMarker = drawGroups &&
                    (draft.Name == GameEventControlFlow.IfCommandName ||
                     draft.Name == GameEventControlFlow.ElseCommandName ||
                     draft.Name == GameEventControlFlow.EndIfCommandName);
                if (drawGroups && draft.Name == GameEventControlFlow.IfCommandName)
                {
                    openGroups.Push(BeginControlFlowGroup(depth));
                }

                using (var row = new EditorGUILayout.HorizontalScope())
                {
                    if (Event.current.type == EventType.Repaint)
                    {
                        commandRowRects.Add(row.rect);
                    }

                    if (!drawGroups)
                    {
                        DrawCommandBlockGuides(depth);
                    }
                    else if (!isGroupMarker && depth > 0)
                    {
                        GUILayout.Space(ControlFlowBodyIndent);
                    }

                    // If、Else、End If 不畫成卡片，而是外框本身的標頭、分隔與結尾。
                    using (var card = isGroupMarker
                               ? new EditorGUILayout.VerticalScope(ControlFlowMarkerStyle)
                               : BeginCommandCard(hasCategoryColor, categoryColor))
                    {
                        // If 的條件屬於標頭：整個 If 區（標題列＋條件）都塗成標頭色。
                        if (isGroupMarker &&
                            draft.Name == GameEventControlFlow.IfCommandName &&
                            Event.current.type == EventType.Repaint)
                        {
                            EditorGUI.DrawRect(
                                card.rect,
                                GetControlFlowHeaderColor(draft.Name, depth));
                        }

                        using (var header = isGroupMarker
                                   ? new EditorGUILayout.HorizontalScope(ControlFlowMarkerHeaderStyle)
                                   : new EditorGUILayout.HorizontalScope())
                        {
                            if (isControlFlow && Event.current.type == EventType.Repaint)
                            {
                                Rect headerRect = header.rect;
                                EditorGUI.DrawRect(
                                    isGroupMarker
                                        ? new Rect(
                                            headerRect.x - ControlFlowMarkerPadding,
                                            headerRect.y,
                                            headerRect.width + ControlFlowMarkerPadding * 2f,
                                            headerRect.height)
                                        : new Rect(
                                            headerRect.x - 3f,
                                            headerRect.y - 2f,
                                            headerRect.width + 6f,
                                            headerRect.height + 4f),
                                    GetControlFlowHeaderColor(draft.Name, depth));
                            }

                            DrawCommandDragHandle(index, dragControlId);
                            EditorGUILayout.LabelField(
                                $"指令 {index + 1:00}",
                                CommandTitleStyle,
                                GUILayout.Width(80f));
                            if (isControlFlow)
                            {
                                EditorGUILayout.LabelField(
                                    FormatControlFlowTitle(draft.Name),
                                    ControlFlowTitleStyle,
                                    GUILayout.Width(160f));
                            }
                            else if (hasCategoryColor)
                            {
                                EditorGUILayout.LabelField(
                                    descriptor.Category,
                                    EditorStyles.miniBoldLabel,
                                    GUILayout.Width(
                                        Mathf.Min(
                                            160f,
                                            EditorStyles.miniBoldLabel.CalcSize(
                                                new GUIContent(descriptor.Category)).x + 8f)));
                            }

                            GUILayout.FlexibleSpace();
                            if (GUILayout.Button(
                                    new GUIContent("向上插入", "在此指令前插入一個空白指令"),
                                    GUILayout.Width(68f),
                                    GUILayout.Height(22f)))
                            {
                                insertIndex = index;
                            }

                            if (GUILayout.Button(
                                    new GUIContent("向下插入", "在此指令後插入一個空白指令"),
                                    GUILayout.Width(68f),
                                    GUILayout.Height(22f)))
                            {
                                insertIndex = index + 1;
                            }

                            if (GUILayout.Button(
                                    new GUIContent("複製", "複製此指令並插入在下一列"),
                                    GUILayout.Width(52f),
                                    GUILayout.Height(22f)))
                            {
                                duplicateIndex = index;
                            }

                            if (GUILayout.Button(
                                    new GUIContent("刪除", "移除此指令"),
                                    GUILayout.Width(52f),
                                    GUILayout.Height(22f)))
                            {
                                removeIndex = index;
                            }
                        }

                        // 流程控制列只顯示標題列，不顯示指令類型，讓區塊邊界一眼可見。
                        if (!isControlFlow)
                        {
                            EditorGUILayout.Space(5f);
                            string previousName = draft.Name;
                            DrawCommandSelector(draft);
                            if (draft.Name == GameEventControlFlow.IfCommandName &&
                                previousName != GameEventControlFlow.IfCommandName)
                            {
                                // 這一列接著會畫出 layout 階段沒有的條件編輯器，Unity 會丟
                                // layout 錯誤、中斷 OnGUI，迴圈後的補 End If 就不會執行。
                                // 所以在這裡直接補上，並結束這次 GUI 事件，下一幀重畫。
                                commandDrafts.Insert(
                                    index + 1,
                                    new GameEventCommandDraft
                                    {
                                        Name = GameEventControlFlow.EndIfCommandName
                                    });
                                session.Commands = GameEventCommandDraftCodec.Serialize(
                                    commandDrafts
                                        .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                                        .ToList());
                                GUI.FocusControl(null);
                                Repaint();
                                GUIUtility.ExitGUI();
                            }
                        }

                        GameEventControlFlowError structureError = structure.GetErrorCode(index);
                        if (structureError != GameEventControlFlowError.None)
                        {
                            EditorGUILayout.HelpBox(
                                FormatControlFlowError(structureError),
                                MessageType.Error);
                        }

                        if (draft.Name == GameEventControlFlow.IfCommandName)
                        {
                            EnsureArgumentCount(draft, descriptor);
                            EditorGUILayout.Space(6f);
                            DrawIfCondition(draft);
                            if (isGroupMarker)
                            {
                                EditorGUILayout.Space(8f);
                            }
                        }
                        else if (draft.Name == GameEventControlFlow.QuitCommandName)
                        {
                            EnsureArgumentCount(draft, descriptor);
                            EditorGUILayout.Space(3f);
                            EditorGUILayout.LabelField(
                                "執行到這裡就結束這個事件，後面的指令都不執行。",
                                EditorStyles.miniLabel);
                        }
                        else if (isControlFlow)
                        {
                            EnsureArgumentCount(draft, descriptor);
                        }
                        else if (isKnownCommand)
                        {
                            EnsureArgumentCount(draft, descriptor);
                            EditorGUILayout.Space(4f);
                            EditorGUI.indentLevel++;
                            for (int argumentIndex = 0;
                                 argumentIndex < descriptor.Parameters.Count;
                                 argumentIndex++)
                            {
                                DrawCommandArgument(draft, descriptor, argumentIndex);
                            }
                            EditorGUI.indentLevel--;
                        }
                        else if (string.IsNullOrWhiteSpace(draft.Name))
                        {
                            EditorGUILayout.HelpBox(
                                "請先選擇指令，再設定它的參數。",
                                MessageType.Info);
                        }
                        else
                        {
                            EditorGUILayout.HelpBox(
                                $"指令「{draft.Name}」尚未註冊，請選擇替代指令。",
                                MessageType.Error);
                        }
                    }

                    if (drawGroups && !isGroupMarker && depth > 0)
                    {
                        GUILayout.Space(ControlFlowMarkerPadding);
                    }
                }

                if (drawGroups && draft.Name == GameEventControlFlow.EndIfCommandName)
                {
                    EndControlFlowGroup(openGroups.Pop());
                }
                else
                {
                    EditorGUILayout.Space(5f);
                }
            }

            HandleCommandDrag(dragControlId);
            HandleCommandLocate();

            if (removeIndex >= 0)
            {
                GameEventCommandDraftOperations.Remove(commandDrafts, removeIndex);
            }
            else if (insertIndex >= 0)
            {
                GameEventCommandDraftOperations.InsertBlank(
                    commandDrafts,
                    insertIndex);
                GUI.FocusControl(null);
            }
            else if (duplicateIndex >= 0)
            {
                GameEventCommandDraftOperations.Duplicate(
                    commandDrafts,
                    duplicateIndex);
                GUI.FocusControl(null);
            }

            DrawAddCommand();
            session.Commands = GameEventCommandDraftCodec.Serialize(
                commandDrafts
                    .Where(draft => !string.IsNullOrWhiteSpace(draft.Name))
                    .ToList());
            EditorGUILayout.Space(6f);
            serializedPreviewFoldout = EditorGUILayout.Foldout(
                serializedPreviewFoldout,
                "進階：序列化內容預覽",
                true);
            if (serializedPreviewFoldout)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextArea(session.Commands, GUILayout.MinHeight(56f));
                }
            }

            EditorGUILayout.Space(8f);
            DrawDocumentSaveButton();
        }

        private void DrawCommandSelector(GameEventCommandDraft draft)
        {
            List<EffectCommandDescriptor> options = catalog.Commands.ToList();
            bool isKnown = catalog.TryGetCommand(draft.Name, out EffectCommandDescriptor current);
            string[] labels;
            int selectedIndex;
            bool isUnselected = string.IsNullOrWhiteSpace(draft.Name);
            if (isUnselected)
            {
                labels = new[] { "請選擇指令…" }
                    .Concat(options.Select(FormatCommandLabel))
                    .ToArray();
                selectedIndex = 0;
            }
            else if (isKnown)
            {
                labels = options.Select(FormatCommandLabel).ToArray();
                selectedIndex = options.IndexOf(current);
            }
            else
            {
                labels = new[] { $"遺失／{draft.Name}" }
                    .Concat(options.Select(FormatCommandLabel))
                    .ToArray();
                selectedIndex = 0;
            }

            int newIndex = EditorGUILayout.Popup("指令類型", selectedIndex, labels);
            if (newIndex == selectedIndex)
            {
                return;
            }

            EffectCommandDescriptor selected = isKnown
                ? options[newIndex]
                : options[newIndex - 1];
            SetCommandDescriptor(draft, selected);
        }

        private void DrawCommandArgument(
            GameEventCommandDraft draft,
            EffectCommandDescriptor descriptor,
            int argumentIndex)
        {
            EffectCommandParameterDefinition parameter = descriptor.Parameters[argumentIndex];
            string label = FormatCommandParameterLabel(parameter);
            string customEditorError = string.Empty;
            if (!string.IsNullOrWhiteSpace(parameter.OptionSourceKey) &&
                EffectCommandArgumentEditorCatalog.TryGetProvider(
                    parameter.OptionSourceKey,
                    out IEffectCommandArgumentEditorProvider customEditor,
                    out customEditorError))
            {
                try
                {
                    customEditor.Draw(
                        new EffectCommandArgumentEditorContext(
                            session.DocumentGuid,
                            descriptor.Name,
                            argumentIndex,
                            draft.Arguments,
                            value =>
                            {
                                draft.Arguments[argumentIndex] = value;
                                session.Commands = GameEventCommandDraftCodec.Serialize(
                                    commandDrafts
                                        .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                                        .ToList());
                                Repaint();
                            }));
                }
                catch (Exception exception)
                {
                    EditorGUILayout.LabelField(label, "無法編輯");
                    EditorGUILayout.HelpBox(
                        $"無法載入「{parameter.OptionSourceKey}」參數編輯器：" +
                        exception.Message,
                        MessageType.Error);
                }

                return;
            }

            if (!string.IsNullOrWhiteSpace(customEditorError))
            {
                EditorGUILayout.LabelField(label, "無法編輯");
                EditorGUILayout.HelpBox(customEditorError, MessageType.Error);
                return;
            }

            CommandArgumentEditorKind editorKind = GetCommandArgumentEditorKind(
                draft,
                descriptor,
                argumentIndex,
                catalog);
            if (editorKind == CommandArgumentEditorKind.Options)
            {
                DrawCommandArgumentOptions(
                    draft,
                    descriptor,
                    argumentIndex,
                    parameter,
                    label);
                return;
            }

            if (editorKind == CommandArgumentEditorKind.ParameterKey)
            {
                DrawParameterKeyDropdown(
                    label,
                    draft.Arguments[argumentIndex],
                    catalog.ParameterEntries,
                    AllParameterTypes,
                    selectedKey =>
                    {
                        draft.Arguments[argumentIndex] = selectedKey;
                        ResetParameterValueArguments(
                            draft,
                            descriptor,
                            argumentIndex,
                            catalog);
                        session.Commands = GameEventCommandDraftCodec.Serialize(
                            commandDrafts
                                .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                                .ToList());
                        Repaint();
                    });
                return;
            }

            if (editorKind == CommandArgumentEditorKind.Boolean)
            {
                bool value = string.Equals(
                    draft.Arguments[argumentIndex],
                    "true",
                    StringComparison.OrdinalIgnoreCase);
                int selectedIndex = EditorGUILayout.Popup(
                    label,
                    value ? 0 : 1,
                    BoolValueLabels);
                draft.Arguments[argumentIndex] =
                    selectedIndex == 0 ? "true" : "false";
                return;
            }

            draft.Arguments[argumentIndex] = EditorGUILayout.TextField(
                label,
                draft.Arguments[argumentIndex] ?? string.Empty);
        }

        internal static CommandArgumentEditorKind GetCommandArgumentEditorKind(
            GameEventCommandDraft draft,
            EffectCommandDescriptor descriptor,
            int argumentIndex,
            GameEventProjectAuthoringCatalog authoringCatalog)
        {
            if (draft == null) throw new ArgumentNullException(nameof(draft));
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            if (authoringCatalog == null)
                throw new ArgumentNullException(nameof(authoringCatalog));

            EffectCommandParameterDefinition parameter =
                descriptor.Parameters[argumentIndex];
            if (!string.IsNullOrWhiteSpace(parameter.OptionSourceKey))
            {
                return CommandArgumentEditorKind.Options;
            }

            if (parameter.Kind == EffectCommandParameterKind.ParameterValue &&
                parameter.ParameterKeySourceIndex < draft.Arguments.Count &&
                authoringCatalog.TryGetParameter(
                    draft.Arguments[parameter.ParameterKeySourceIndex],
                    out ParameterDefinition sourceParameter) &&
                sourceParameter.Type == ParameterType.Bool)
            {
                return CommandArgumentEditorKind.Boolean;
            }

            return parameter.Kind == EffectCommandParameterKind.ParameterKey
                ? CommandArgumentEditorKind.ParameterKey
                : CommandArgumentEditorKind.Text;
        }

        private static void ResetParameterValueArguments(
            GameEventCommandDraft draft,
            EffectCommandDescriptor descriptor,
            int parameterKeyArgumentIndex,
            GameEventProjectAuthoringCatalog authoringCatalog)
        {
            if (!authoringCatalog.TryGetParameter(
                    draft.Arguments[parameterKeyArgumentIndex],
                    out ParameterDefinition sourceParameter))
            {
                return;
            }

            for (int index = 0; index < descriptor.Parameters.Count; index++)
            {
                EffectCommandParameterDefinition parameter = descriptor.Parameters[index];
                if (parameter.Kind != EffectCommandParameterKind.ParameterValue ||
                    parameter.ParameterKeySourceIndex != parameterKeyArgumentIndex)
                {
                    continue;
                }

                draft.Arguments[index] = sourceParameter.Type == ParameterType.Bool
                    ? "false"
                    : sourceParameter.Type == ParameterType.String
                        ? string.Empty
                        : "0";
            }
        }

        private void DrawCommandArgumentOptions(
            GameEventCommandDraft draft,
            EffectCommandDescriptor descriptor,
            int argumentIndex,
            EffectCommandParameterDefinition parameter,
            string label)
        {
            if (!EffectCommandArgumentOptionCatalog.TryGetProvider(
                    parameter.OptionSourceKey,
                    out IEffectCommandArgumentOptionProvider provider,
                    out string providerError))
            {
                EditorGUILayout.LabelField(label, "無法選擇");
                EditorGUILayout.HelpBox(providerError, MessageType.Error);
                return;
            }

            IReadOnlyList<EffectCommandArgumentOption> options;
            try
            {
                options = EffectCommandArgumentOptionCatalog.GetOptions(
                    provider,
                    new EffectCommandArgumentOptionContext(
                        descriptor.Name,
                        argumentIndex,
                        draft.Arguments));
            }
            catch (Exception exception)
            {
                EditorGUILayout.LabelField(label, "無法選擇");
                EditorGUILayout.HelpBox(
                    $"無法載入「{parameter.OptionSourceKey}」選項：{exception.Message}",
                    MessageType.Error);
                return;
            }

            string currentValue = draft.Arguments[argumentIndex] ?? string.Empty;
            EffectCommandArgumentOption[] currentMatches = options
                .Where(option => option != null && string.Equals(
                    option.Value,
                    currentValue,
                    StringComparison.Ordinal))
                .ToArray();

            Rect controlRect = EditorGUILayout.GetControlRect();
            Rect buttonRect = EditorGUI.PrefixLabel(
                controlRect,
                new GUIContent(label));
            GUIContent content;
            if (currentMatches.Length == 1)
            {
                EffectCommandArgumentOption current = currentMatches[0];
                content = new GUIContent(
                    current.Label,
                    BuildArgumentOptionTooltip(current));
            }
            else if (currentMatches.Length > 1)
            {
                content = new GUIContent(
                    "目標重複",
                    $"有 {currentMatches.Length} 個選項使用相同識別值。");
            }
            else
            {
                content = string.IsNullOrWhiteSpace(currentValue)
                    ? new GUIContent("選擇項目…")
                    : new GUIContent("目標遺失");
            }

            using (new EditorGUI.DisabledScope(options.Count == 0))
            {
                if (EditorGUI.DropdownButton(
                        buttonRect,
                        content,
                        FocusType.Keyboard))
                {
                    var dropdown = new EffectCommandArgumentAdvancedDropdown(
                        new AdvancedDropdownState(),
                        $"選擇 {parameter.Name}",
                        options,
                        selectedValue =>
                        {
                            draft.Arguments[argumentIndex] = selectedValue;
                            session.Commands = GameEventCommandDraftCodec.Serialize(
                                commandDrafts
                                    .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                                    .ToList());
                            Repaint();
                        });
                    dropdown.Show(buttonRect);
                }
            }

            if (options.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    $"「{parameter.OptionSourceKey}」目前沒有可選項目。",
                    MessageType.Warning);
                return;
            }

            if (currentMatches.Length > 1)
            {
                EditorGUILayout.HelpBox(
                    "多個選項使用相同識別值，runtime 無法判斷。\n" +
                    "請分別定位物件並修正重複值。",
                    MessageType.Error);
                foreach (EffectCommandArgumentOption match in currentMatches)
                {
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        EditorGUILayout.LabelField(
                            BuildArgumentOptionTooltip(match),
                            EditorStyles.wordWrappedMiniLabel);
                        DrawCommandArgumentOptionControls(match);
                    }
                }

                return;
            }

            if (currentMatches.Length == 0)
            {
                if (!string.IsNullOrWhiteSpace(currentValue))
                {
                    EditorGUILayout.HelpBox(
                        "目前找不到原先選取的目標，請重新選擇。",
                        MessageType.Warning);
                }

                return;
            }

            DrawCommandArgumentOptionDetails(currentMatches[0]);
        }

        private static void DrawCommandArgumentOptionDetails(
            EffectCommandArgumentOption option)
        {
            if (!string.IsNullOrWhiteSpace(option.Description))
            {
                EditorGUILayout.HelpBox(option.Description, MessageType.None);
            }

            DrawCommandArgumentOptionControls(option);
        }

        private static void DrawCommandArgumentOptionControls(
            EffectCommandArgumentOption option)
        {
            if (option.Target == null && option.Preview == null)
            {
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(option.Target == null))
                {
                    if (GUILayout.Button("定位物件", GUILayout.Width(82f)))
                    {
                        Selection.activeObject = option.Target;
                        EditorGUIUtility.PingObject(option.Target);
                    }
                }

                using (new EditorGUI.DisabledScope(option.Preview == null))
                {
                    if (GUILayout.Button("Solo 預覽", GUILayout.Width(82f)))
                    {
                        option.Preview?.Invoke();
                    }
                }
            }
        }

        private static string BuildArgumentOptionTooltip(
            EffectCommandArgumentOption option)
        {
            string location = string.IsNullOrWhiteSpace(option.Group)
                ? option.Value
                : option.Group + " / " + option.Value;
            return string.IsNullOrWhiteSpace(option.Description)
                ? location
                : location + "\n" + option.Description;
        }

        private void DrawParameterKeyDropdown(
            string label,
            string currentValue,
            IReadOnlyList<ParameterAuthoringEntry> entries,
            IReadOnlyList<ParameterType> creatableTypes,
            Action<string> onSelected)
        {
            if (entries.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "目前沒有可選參數，可從下方選單直接新增。",
                    MessageType.Info);
            }

            Rect controlRect = EditorGUILayout.GetControlRect();
            Rect buttonRect = string.IsNullOrWhiteSpace(label)
                ? controlRect
                : EditorGUI.PrefixLabel(controlRect, new GUIContent(label));
            GUIContent content;
            if (catalog.TryGetParameterEntry(
                    currentValue,
                    out ParameterAuthoringEntry currentEntry))
            {
                content = new GUIContent(
                    currentEntry.TableDisplayName + " / " +
                    ParameterKeyAdvancedDropdown.FormatEntryLabel(currentEntry),
                    currentEntry.AssetPath);
            }
            else
            {
                content = string.IsNullOrWhiteSpace(currentValue)
                    ? new GUIContent("選擇或新增參數…")
                    : new GUIContent($"遺失／{currentValue}");
            }

            if (!EditorGUI.DropdownButton(
                    buttonRect,
                    content,
                    FocusType.Keyboard))
            {
                return;
            }

            ParameterKeyAdvancedDropdown dropdown =
                new ParameterKeyAdvancedDropdown(
                    new AdvancedDropdownState(),
                    entries,
                    onSelected,
                    () => ShowCreateParameterPopup(
                        buttonRect,
                        creatableTypes,
                        onSelected));
            dropdown.Show(buttonRect);
        }

        private void ShowCreateParameterPopup(
            Rect anchorRect,
            IReadOnlyList<ParameterType> creatableTypes,
            Action<string> onSelected)
        {
            PopupWindow.Show(
                anchorRect,
                new CreateParameterPopupContent(
                    ParameterWorkspace,
                    creatableTypes,
                    key =>
                    {
                        RefreshCatalog(false);
                        onSelected(key);
                        SyncUnsavedState();
                        SetStatus(
                            $"已新增並選取參數「{key}」；" +
                            "參數表尚未儲存。",
                            MessageType.Info);
                        Repaint();
                    }));
        }

        private void DrawAddCommand()
        {
            if (GUILayout.Button("＋ 新增指令", GUILayout.Height(32f)))
            {
                commandDrafts.Add(new GameEventCommandDraft());
                GUI.FocusControl(null);
            }
        }

        private void SetCommandDescriptor(
            GameEventCommandDraft draft,
            EffectCommandDescriptor descriptor)
        {
            draft.Name = descriptor.Name;
            draft.Arguments.Clear();
            for (int index = 0; index < descriptor.Parameters.Count; index++)
            {
                EffectCommandParameterDefinition parameter = descriptor.Parameters[index];
                if (parameter.Kind == EffectCommandParameterKind.ParameterKey &&
                    catalog.ParameterEntries.Count > 0)
                {
                    draft.Arguments.Add(
                        catalog.ParameterEntries[0].Definition.Key);
                    continue;
                }

                draft.Arguments.Add(string.Empty);
            }

            for (int index = 0; index < descriptor.Parameters.Count; index++)
            {
                if (descriptor.Parameters[index].Kind ==
                    EffectCommandParameterKind.ParameterKey)
                {
                    ResetParameterValueArguments(draft, descriptor, index, catalog);
                }
            }

            if (descriptor.Name == GameEventControlFlow.IfCommandName)
            {
                ParameterAuthoringEntry firstConditionParameter = catalog.ParameterEntries
                    .FirstOrDefault(entry => GameEventConditionGui.IsSupportedParameterType(
                        entry.Definition.Type));
                if (firstConditionParameter != null)
                {
                    draft.Arguments[0] = GameEventConditionDraftCodec.Serialize(
                        GameEventConditionGui.CreateDefaultRoot(
                            firstConditionParameter.Definition));
                }
            }
        }

        private sealed class IfConditionCache
        {
            public string Source;
            public GameEventConditionGroupDraft Root;
            public string Error;
        }

        private void DrawIfCondition(GameEventCommandDraft draft)
        {
            string source = draft.Arguments[0] ?? string.Empty;
            if (!ifConditionCaches.TryGetValue(draft, out IfConditionCache cache) ||
                !string.Equals(cache.Source, source, StringComparison.Ordinal))
            {
                cache = new IfConditionCache { Source = source };
                try
                {
                    cache.Root = GameEventConditionDraftCodec.Parse(source);
                }
                catch (Exception exception)
                {
                    cache.Error = exception.Message;
                }

                ifConditionCaches[draft] = cache;
            }

            if (cache.Error != null)
            {
                EditorGUILayout.HelpBox(
                    "此條件使用了圖形介面不支援的語法，只能直接編輯公式：" + cache.Error,
                    MessageType.Error);
                draft.Arguments[0] = EditorGUILayout.TextField("條件公式", source);
                return;
            }

            ParameterAuthoringEntry[] conditionParameters = catalog.ParameterEntries
                .Where(entry => GameEventConditionGui.IsSupportedParameterType(
                    entry.Definition.Type))
                .ToArray();
            if (conditionParameters.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    "先新增布林或數值參數，才能建立條件。",
                    MessageType.Warning);
                return;
            }

            bool changed = GameEventConditionGui.DrawGroup(
                cache.Root,
                conditionParameters,
                () => catalog,
                true,
                "尚未設定條件；If 至少需要一個條件。",
                ShowCreateParameterPopup,
                () =>
                {
                    ApplyIfCondition(draft, cache);
                    Repaint();
                },
                out bool _);
            if (changed)
            {
                ApplyIfCondition(draft, cache);
            }
        }

        private static void ApplyIfCondition(
            GameEventCommandDraft draft,
            IfConditionCache cache)
        {
            string serialized = GameEventConditionDraftCodec.Serialize(cache.Root);
            draft.Arguments[0] = serialized;
            cache.Source = serialized;
        }

        // 顏色在 Project Settings > Kaha Game Core > Game Event Editor 設定。
        // 每一層 If 用不同顏色；If、End If 的標題列與該層的外框同色，配對一眼可見。
        private static ControlFlowColorSettings ControlFlowColors =>
            GameEventEditorProjectSettings.instance.ControlFlowColors;

        private const float CommandBlockIndentWidth = 22f;
        private const float CommandBlockGapHeight = 10f;

        private static GUIStyle controlFlowTitleStyle;

        private static GUIStyle ControlFlowTitleStyle
        {
            get
            {
                if (controlFlowTitleStyle == null)
                {
                    controlFlowTitleStyle = new GUIStyle(EditorStyles.boldLabel)
                    {
                        fontSize = 14
                    };
                    controlFlowTitleStyle.normal.textColor = Color.white;
                }

                return controlFlowTitleStyle;
            }
        }

        private static Color GetControlFlowBlockColor(int depth)
        {
            return ControlFlowColors.GetBlockColor(depth);
        }

        private static Color GetControlFlowHeaderColor(string commandName, int depth)
        {
            switch (commandName)
            {
                case GameEventControlFlow.ElseCommandName: return ControlFlowColors.ElseColor;
                case GameEventControlFlow.QuitCommandName: return ControlFlowColors.QuitColor;
                default: return GetControlFlowBlockColor(depth);
            }
        }

        private static readonly int CommandDragHint = "GameEventCommandDrag".GetHashCode();
        private static readonly Color CommandDropLineColor = new Color(0.25f, 0.6f, 1f, 1f);
        private static readonly Color CommandDraggingOverlayColor = new Color(0.25f, 0.6f, 1f, 0.18f);
        private const float CommandDragHandleWidth = 18f;

        // 每次 Repaint 記錄每一列的範圍，拖曳時以上一次 Repaint 的範圍判斷放下位置。
        private readonly List<Rect> commandRowRects = new List<Rect>();
        private int draggingCommandIndex = -1;
        private int commandDropIndex = -1;

        /// <summary>
        /// Draws the grip at the left of a command's title row. Pressing it
        /// starts dragging that row; <see cref="HandleCommandDrag"/> finishes it.
        /// </summary>
        private void DrawCommandDragHandle(int index, int dragControlId)
        {
            Rect rect = GUILayoutUtility.GetRect(
                CommandDragHandleWidth,
                22f,
                GUILayout.Width(CommandDragHandleWidth),
                GUILayout.Height(22f));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Pan);
            Event current = Event.current;
            if (current.type == EventType.Repaint)
            {
                Color color = EditorGUIUtility.isProSkin
                    ? new Color(1f, 1f, 1f, 0.45f)
                    : new Color(0f, 0f, 0f, 0.45f);
                float lineWidth = 10f;
                float x = rect.x + (rect.width - lineWidth) * 0.5f;
                float y = rect.center.y - 4f;
                for (int line = 0; line < 3; line++)
                {
                    EditorGUI.DrawRect(new Rect(x, y + line * 4f, lineWidth, 2f), color);
                }
            }
            else if (current.type == EventType.MouseDown &&
                     current.button == 0 &&
                     rect.Contains(current.mousePosition))
            {
                // IMGUI 的文字欄位以 control ID 保留編輯中的文字，列移動後會套到別的指令上，
                // 所以開始拖曳前先結束編輯。
                GUI.FocusControl(null);
                EditorGUIUtility.editingTextField = false;
                GUIUtility.hotControl = dragControlId;
                draggingCommandIndex = index;
                commandDropIndex = index;
                current.Use();
            }
        }

        /// <summary>
        /// Tracks the dragged row, draws where it will land and moves it on
        /// mouse up. Runs after every row is drawn, so the row rects are known.
        /// </summary>
        private void HandleCommandDrag(int dragControlId)
        {
            if (draggingCommandIndex < 0)
            {
                return;
            }

            Event current = Event.current;
            if (draggingCommandIndex >= commandDrafts.Count)
            {
                CancelCommandDrag();
                return;
            }

            switch (current.GetTypeForControl(dragControlId))
            {
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == dragControlId)
                    {
                        commandDropIndex = FindCommandDropIndex(current.mousePosition.y);
                        current.Use();
                        Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == dragControlId)
                    {
                        GUIUtility.hotControl = 0;
                        int from = draggingCommandIndex;
                        int to = FindCommandDropIndex(current.mousePosition.y);
                        draggingCommandIndex = -1;
                        commandDropIndex = -1;
                        GameEventCommandDraftOperations.Move(
                            commandDrafts,
                            fromIndex: from,
                            insertBefore: to);
                        current.Use();
                        Repaint();
                    }
                    break;
                case EventType.KeyDown:
                    if (current.keyCode == KeyCode.Escape)
                    {
                        GUIUtility.hotControl = 0;
                        CancelCommandDrag();
                        current.Use();
                        Repaint();
                    }
                    break;
                case EventType.Repaint:
                    if (GUIUtility.hotControl != dragControlId)
                    {
                        // 拖曳中途失去控制（例如視窗失焦），放棄這次拖曳。
                        CancelCommandDrag();
                        break;
                    }

                    DrawCommandDragFeedback();
                    break;
            }
        }

        private const double CommandFlashDuration = 1.5;
        private const float CommandLocateTopMargin = 40f;
        private static readonly Color CommandFlashColor = new Color(1f, 0.3f, 0.25f, 0.4f);

        private const float StatusMinHeight = 40f;
        private const float StatusMaxHeight = 160f;
        private const float StatusIconWidth = 48f;
        [NonSerialized] private Vector2 statusScrollPosition;

        /// <summary>
        /// Draws the status below the scrolling content, so the result of a
        /// button at the top of the window is always on screen. Uses no layout
        /// group: the message can appear in the middle of a GUI event.
        /// </summary>
        private void DrawStatus()
        {
            if (string.IsNullOrEmpty(statusMessage))
            {
                return;
            }

            float textHeight = EditorStyles.helpBox.CalcHeight(
                new GUIContent(statusMessage),
                position.width - StatusIconWidth);
            float height = Mathf.Max(StatusMinHeight, textHeight);
            Rect rect = GUILayoutUtility.GetRect(
                0f,
                Mathf.Min(height, StatusMaxHeight),
                GUILayout.ExpandWidth(true),
                GUILayout.ExpandHeight(false));
            if (height <= StatusMaxHeight)
            {
                EditorGUI.HelpBox(rect, statusMessage, statusType);
            }
            else
            {
                const float scrollbarWidth = 16f;
                height = Mathf.Max(
                    StatusMinHeight,
                    EditorStyles.helpBox.CalcHeight(
                        new GUIContent(statusMessage),
                        position.width - StatusIconWidth - scrollbarWidth));
                Rect content = new Rect(0f, 0f, rect.width - scrollbarWidth, height);
                statusScrollPosition = GUI.BeginScrollView(rect, statusScrollPosition, content);
                EditorGUI.HelpBox(content, statusMessage, statusType);
                GUI.EndScrollView();
            }

            DrawLocateStatusCommandButton();
        }

        private void DrawLocateStatusCommandButton()
        {
            int index = statusType == MessageType.Error && statusCommand != null
                ? commandDrafts.IndexOf(statusCommand)
                : -1;
            if (index < 0 ||
                !GUILayout.Button($"定位（指令 {index + 1:00}）", GUILayout.Height(28f)))
            {
                return;
            }

            GUI.FocusControl(null);
            selectedTab = EditorTab.GameEvent;
            pendingLocateCommand = statusCommand;
            Repaint();
        }

        /// <summary>
        /// Scrolls to the row requested by the locate button and flashes it.
        /// Runs after every row is drawn, so the row rects are known.
        /// </summary>
        private void HandleCommandLocate()
        {
            if (Event.current.type != EventType.Repaint ||
                commandRowRects.Count != commandDrafts.Count)
            {
                return;
            }

            if (pendingLocateCommand != null)
            {
                int target = commandDrafts.IndexOf(pendingLocateCommand);
                pendingLocateCommand = null;
                if (target >= 0)
                {
                    gameEventScrollPosition.y = Mathf.Max(
                        0f,
                        commandRowRects[target].y - CommandLocateTopMargin);
                    flashingCommand = commandDrafts[target];
                    flashStartedAt = EditorApplication.timeSinceStartup;
                    Repaint();
                }
            }

            if (flashingCommand == null)
            {
                return;
            }

            int index = commandDrafts.IndexOf(flashingCommand);
            float progress = (float)(
                (EditorApplication.timeSinceStartup - flashStartedAt) / CommandFlashDuration);
            if (index < 0 || progress >= 1f)
            {
                flashingCommand = null;
                return;
            }

            Color color = CommandFlashColor;
            color.a *= 1f - progress;
            EditorGUI.DrawRect(commandRowRects[index], color);
            Repaint();
        }

        private void CancelCommandDrag()
        {
            draggingCommandIndex = -1;
            commandDropIndex = -1;
        }

        private int FindCommandDropIndex(float mouseY)
        {
            if (commandRowRects.Count != commandDrafts.Count)
            {
                return draggingCommandIndex;
            }

            for (int index = 0; index < commandRowRects.Count; index++)
            {
                if (mouseY < commandRowRects[index].center.y)
                {
                    return index;
                }
            }

            return commandRowRects.Count;
        }

        private void DrawCommandDragFeedback()
        {
            if (commandRowRects.Count != commandDrafts.Count ||
                draggingCommandIndex >= commandRowRects.Count)
            {
                return;
            }

            EditorGUI.DrawRect(commandRowRects[draggingCommandIndex], CommandDraggingOverlayColor);
            if (commandDropIndex < 0 ||
                commandDropIndex == draggingCommandIndex ||
                commandDropIndex == draggingCommandIndex + 1)
            {
                return;
            }

            // 放下位置畫在兩列之間的空隙中央。
            Rect reference;
            float y;
            if (commandDropIndex >= commandRowRects.Count)
            {
                reference = commandRowRects[commandRowRects.Count - 1];
                y = reference.yMax + 2f;
            }
            else
            {
                reference = commandRowRects[commandDropIndex];
                y = commandDropIndex == 0
                    ? reference.y - 2f
                    : (commandRowRects[commandDropIndex - 1].yMax + reference.y) * 0.5f;
            }

            EditorGUI.DrawRect(new Rect(reference.x, y - 1.5f, reference.width, 3f), CommandDropLineColor);
        }

        /// <summary>
        /// Indents a command card by its If depth and draws one vertical line
        /// per enclosing block, so the rows inside If／Else read as a block.
        /// </summary>
        private static void DrawCommandBlockGuides(int depth)
        {
            for (int level = 0; level < depth; level++)
            {
                Rect rect = GUILayoutUtility.GetRect(
                    CommandBlockIndentWidth,
                    1f,
                    GUILayout.Width(CommandBlockIndentWidth),
                    GUILayout.ExpandHeight(true));
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(
                        new Rect(rect.x + 8f, rect.y - 3f, 4f, rect.height + 8f),
                        GetControlFlowBlockColor(level));
                }
            }
        }

        private const float ControlFlowBodyIndent = 16f;
        private const float ControlFlowMarkerPadding = 8f;
        private static GUIStyle controlFlowMarkerStyle;
        private static GUIStyle controlFlowMarkerHeaderStyle;

        private static GUIStyle ControlFlowMarkerStyle
        {
            get
            {
                if (controlFlowMarkerStyle == null)
                {
                    controlFlowMarkerStyle = new GUIStyle
                    {
                        padding = new RectOffset(
                            (int)ControlFlowMarkerPadding,
                            (int)ControlFlowMarkerPadding,
                            0,
                            0)
                    };
                }

                return controlFlowMarkerStyle;
            }
        }

        private static GUIStyle ControlFlowMarkerHeaderStyle
        {
            get
            {
                if (controlFlowMarkerHeaderStyle == null)
                {
                    controlFlowMarkerHeaderStyle = new GUIStyle
                    {
                        padding = new RectOffset(0, 0, 5, 5)
                    };
                }

                return controlFlowMarkerHeaderStyle;
            }
        }
        private static GUIStyle controlFlowGroupStyle;

        private static GUIStyle ControlFlowGroupStyle
        {
            get
            {
                if (controlFlowGroupStyle == null)
                {
                    controlFlowGroupStyle = new GUIStyle
                    {
                        padding = new RectOffset(0, 0, 0, 0),
                        margin = new RectOffset(0, 0, 0, 0)
                    };
                }

                return controlFlowGroupStyle;
            }
        }

        /// <summary>
        /// Opens the frame that holds one If…Else…End If group: a tinted
        /// background with a border in the group's depth color. A nested group
        /// is indented like the other rows of the block that contains it.
        /// Returns whether an indenting horizontal scope was opened.
        /// </summary>
        private static bool BeginControlFlowGroup(int depth)
        {
            EditorGUILayout.Space(CommandBlockGapHeight * 0.5f);
            bool nested = depth > 0;
            if (nested)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(ControlFlowBodyIndent);
            }

            Rect rect = EditorGUILayout.BeginVertical(ControlFlowGroupStyle);
            if (Event.current.type == EventType.Repaint)
            {
                Color color = GetControlFlowBlockColor(depth);
                EditorGUI.DrawRect(rect, new Color(
                        color.r,
                        color.g,
                        color.b,
                        ControlFlowColors.FrameBackgroundAlpha));
                const float border = 2f;
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, border), color);
                EditorGUI.DrawRect(
                    new Rect(rect.x, rect.yMax - border, rect.width, border),
                    color);
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, border, rect.height), color);
                EditorGUI.DrawRect(
                    new Rect(rect.xMax - border, rect.y, border, rect.height),
                    color);
            }

            return nested;
        }

        private static void EndControlFlowGroup(bool nested)
        {
            EditorGUILayout.EndVertical();
            if (nested)
            {
                GUILayout.Space(ControlFlowMarkerPadding);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space(CommandBlockGapHeight);
        }

        private static string FormatControlFlowTitle(string commandName)
        {
            switch (commandName)
            {
                case GameEventControlFlow.IfCommandName: return "如果（If）";
                case GameEventControlFlow.ElseCommandName: return "否則（Else）";
                case GameEventControlFlow.EndIfCommandName: return "結束如果（End If）";
                case GameEventControlFlow.QuitCommandName: return "結束事件（Quit）";
                default: return commandName;
            }
        }

        internal static string FormatControlFlowError(GameEventControlFlowError error)
        {
            switch (error)
            {
                case GameEventControlFlowError.ElseWithoutIf:
                    return "Else 前面沒有對應的 If。";
                case GameEventControlFlowError.DuplicateElse:
                    return "同一個 If 只能有一個 Else。";
                case GameEventControlFlowError.EndIfWithoutIf:
                    return "End If 前面沒有對應的 If。";
                case GameEventControlFlowError.IfWithoutEndIf:
                    return "這個 If 後面缺少對應的 End If。";
                default:
                    return string.Empty;
            }
        }

        private static void EnsureArgumentCount(
            GameEventCommandDraft draft,
            EffectCommandDescriptor descriptor)
        {
            while (draft.Arguments.Count < descriptor.Parameters.Count)
            {
                draft.Arguments.Add(string.Empty);
            }

            if (draft.Arguments.Count > descriptor.Parameters.Count)
            {
                draft.Arguments.RemoveRange(
                    descriptor.Parameters.Count,
                    draft.Arguments.Count - descriptor.Parameters.Count);
            }
        }

        private void LoadFromDialog()
        {
            string selectedPath = EditorUtility.OpenFilePanel(
                "開啟遊戲事件",
                Application.dataPath,
                "json");
            if (string.IsNullOrEmpty(selectedPath))
            {
                return;
            }

            bool loaded = RunCommand(
                () =>
                {
                    session.LoadDocument(selectedPath);
                    return session.ValidateDocument();
                },
                document => $"已開啟：{document.DisplayName}。");
            if (loaded)
            {
                RefreshCatalog(false);
                RefreshConditionDrafts();
                RefreshCommandDrafts();
            }
        }

        private bool SaveCurrentDocument()
        {
            if (!session.HasOpenFile)
            {
                SetStatus("目前沒有開啟的遊戲事件檔案。", MessageType.Error);
                return false;
            }

            if (ParameterWorkspace.HasUnsavedChanges && !SaveAllParameterTables())
            {
                return false;
            }

            bool saved = RunCommand(
                () =>
                {
                    ValidateEditorDocument();
                    session.SaveDocument(session.AssetPath);
                    return session.ValidateDocument();
                },
                document => $"已儲存：{document.DisplayName}。");
            if (saved)
            {
                EventCatalogEditor.Refresh();
            }

            return saved;
        }

        private bool SaveAsFromDialog()
        {
            string selectedPath = EditorUtility.SaveFilePanelInProject(
                "儲存遊戲事件",
                GetDefaultFileName(),
                "json",
                "將遊戲事件 JSON 儲存在 Assets/ 下。");
            if (string.IsNullOrEmpty(selectedPath))
            {
                return false;
            }

            selectedPath = EnsureGameEventExtension(selectedPath);

            if (ParameterWorkspace.HasUnsavedChanges && !SaveAllParameterTables())
            {
                return false;
            }

            bool saved = RunCommand(
                () =>
                {
                    ValidateEditorDocument();
                    session.SaveDocument(selectedPath);
                    return session.ValidateDocument();
                },
                document => $"已儲存：{document.DisplayName}。");
            if (saved)
            {
                EventCatalogEditor.Refresh();
            }

            return saved;
        }

        internal static string EnsureGameEventExtension(string assetPath)
        {
            if (assetPath.EndsWith(".gameevent.json", StringComparison.OrdinalIgnoreCase))
            {
                return assetPath;
            }

            return assetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? assetPath.Substring(0, assetPath.Length - ".json".Length) +
                    ".gameevent.json"
                : assetPath + ".gameevent.json";
        }

        private string GetDefaultFileName()
        {
            string fileName = string.IsNullOrWhiteSpace(session.DisplayName)
                ? "NewGameEvent"
                : session.DisplayName;
            foreach (char invalidCharacter in Path.GetInvalidFileNameChars())
            {
                fileName = fileName.Replace(invalidCharacter, '_');
            }

            return fileName + ".gameevent";
        }

        private bool ConfirmDiscardChanges()
        {
            return !session.IsDirty || EditorUtility.DisplayDialog(
                "遊戲事件尚未儲存",
                "要捨棄目前尚未儲存的變更嗎？",
                "捨棄變更",
                "取消");
        }

        private void ForceTriggerEditorDocument()
        {
            if (!EditorApplication.isPlaying)
            {
                SetStatus("進入 Play 模式後才能強制觸發。", MessageType.Warning);
                return;
            }

            DefaultSimpleGameLauncher launcher =
                FindFirstObjectByType<DefaultSimpleGameLauncher>();
            if (launcher == null || !launcher.IsReady || launcher.Context == null)
            {
                SetStatus(
                    "目前場景沒有已初始化的 DefaultSimpleGameLauncher，無法強制觸發。",
                    MessageType.Error);
                return;
            }

            GameEventDocument document;
            try
            {
                document = ValidateEditorDocument();
            }
            catch (Exception exception)
            {
                SetStatus(
                    "無法強制觸發：" + exception.Message,
                    MessageType.Error,
                    FindErrorCommand(exception, commandDrafts));
                return;
            }

            SetStatus($"已強制觸發：{document.DisplayName}。", MessageType.Info);
            ForceTriggerAsync(launcher.Events, launcher.Context, document, commandDrafts.ToArray())
                .Forget();
        }

        private async UniTaskVoid ForceTriggerAsync(
            GameEventRunner runner,
            EventContext context,
            GameEventDocument document,
            IReadOnlyList<GameEventCommandDraft> triggeredDrafts)
        {
            string message;
            MessageType messageType;
            GameEventCommandDraft errorCommand = null;
            try
            {
                await runner.ForceRunAsync(document, context);
                message = $"強制觸發完成：{document.DisplayName}。";
                messageType = MessageType.Info;
            }
            catch (OperationCanceledException)
            {
                message = $"強制觸發已取消：{document.DisplayName}。";
                messageType = MessageType.Warning;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                message = "強制觸發失敗：" + exception.Message;
                messageType = MessageType.Error;
                errorCommand = FindErrorCommand(exception, triggeredDrafts);
            }

            // The window may have been closed while the event was running.
            if (this != null)
            {
                SetStatus(message, messageType, errorCommand);
            }
        }

        private bool RunCommand(
            Func<GameEventDocument> command,
            Func<GameEventDocument, string> successMessage)
        {
            try
            {
                GameEventDocument document = command();
                SetStatus(successMessage(document), MessageType.Info);
                SyncUnsavedState();
                return true;
            }
            catch (Exception exception)
            {
                SetStatus(
                    exception.Message,
                    MessageType.Error,
                    FindErrorCommand(exception, commandDrafts));
                return false;
            }
        }

        private GameEventDocument ValidateEditorDocument()
        {
            EnsureCatalog();
            if (catalog.Errors.Count > 0)
            {
                throw new InvalidOperationException(
                    "參數表設定無效：\n" + string.Join("\n", catalog.Errors));
            }

            ValidateCommands(commandDrafts, catalog);

            if (catalog.Parameters.Count > 0)
            {
                ParameterStore conditionStore = new ParameterStore(catalog.Parameters);
                var conditionResult = conditionStore.EvaluateCondition(session.Condition);
                if (!conditionResult.IsSuccess)
                {
                    throw new InvalidOperationException(
                        "執行條件無效：" + conditionResult.Error);
                }

                for (int index = 0; index < commandDrafts.Count; index++)
                {
                    GameEventCommandDraft draft = commandDrafts[index];
                    if (draft.Name != GameEventControlFlow.IfCommandName)
                    {
                        continue;
                    }

                    var ifResult = conditionStore.EvaluateCondition(draft.Arguments[0]);
                    if (!ifResult.IsSuccess)
                    {
                        throw new GameEventCommandException(
                            index,
                            $"第 {index + 1} 筆指令的 If 條件無效：" + ifResult.Error);
                    }
                }
            }

            session.Commands = GameEventCommandDraftCodec.Serialize(commandDrafts);
            return session.ValidateDocument();
        }

        internal static void ValidateCommands(
            IReadOnlyList<GameEventCommandDraft> drafts,
            GameEventProjectAuthoringCatalog catalog)
        {
            for (int index = 0; index < drafts.Count; index++)
            {
                GameEventCommandDraft draft = drafts[index];
                if (string.IsNullOrWhiteSpace(draft.Name))
                {
                    throw new GameEventCommandException(
                        index,
                        $"第 {index + 1} 筆指令尚未選擇指令類型。");
                }

                if (!catalog.TryGetCommand(draft.Name, out EffectCommandDescriptor descriptor))
                {
                    throw new GameEventCommandException(
                        index,
                        $"第 {index + 1} 筆使用了尚未註冊的指令「{draft.Name}」。");
                }

                if (draft.Arguments.Count != descriptor.Parameters.Count)
                {
                    throw new GameEventCommandException(
                        index,
                        $"第 {index + 1} 筆指令「{draft.Name}」需要 {descriptor.Parameters.Count} 個參數。");
                }

                for (int argumentIndex = 0;
                     argumentIndex < descriptor.Parameters.Count;
                     argumentIndex++)
                {
                    if (string.IsNullOrWhiteSpace(draft.Arguments[argumentIndex]))
                    {
                        throw new GameEventCommandException(
                            index,
                            $"第 {index + 1} 筆指令「{draft.Name}」的參數「" +
                            $"{descriptor.Parameters[argumentIndex].Name}」不可留空。");
                    }

                    if (descriptor.Parameters[argumentIndex].Kind ==
                            EffectCommandParameterKind.ParameterKey &&
                        !catalog.TryGetParameter(
                            draft.Arguments[argumentIndex],
                            out ParameterDefinition _))
                    {
                        throw new GameEventCommandException(
                            index,
                            $"第 {index + 1} 筆指令「{draft.Name}」引用了不存在的參數「" +
                            $"{draft.Arguments[argumentIndex]}」。");
                    }
                }
            }

            GameEventCommandStructure structure = GameEventControlFlow.Analyze(
                drafts.Select(draft => draft.Name).ToArray());
            if (!structure.IsValid)
            {
                throw new GameEventCommandException(
                    structure.FirstErrorIndex,
                    $"第 {structure.FirstErrorIndex + 1} 筆指令：" +
                    FormatControlFlowError(
                        structure.GetErrorCode(structure.FirstErrorIndex)));
            }
        }

        /// <summary>
        /// The row an error points at, among the rows as they were when the
        /// failing operation started; null when it is not tied to one row.
        /// </summary>
        internal static GameEventCommandDraft FindErrorCommand(
            Exception exception,
            IReadOnlyList<GameEventCommandDraft> drafts)
        {
            int index;
            switch (exception)
            {
                case GameEventCommandException commandException:
                    index = commandException.CommandIndex;
                    break;
                case GameEventException eventException:
                    index = eventException.CommandIndex ?? -1;
                    break;
                default:
                    index = -1;
                    break;
            }

            return index >= 0 && index < drafts.Count ? drafts[index] : null;
        }

        private void RefreshCatalog(bool showStatus)
        {
            if (selectedParameterTables == null)
            {
                LoadParameterTableSettings();
                ParameterWorkspace.Bind(selectedParameterTables);
            }

            IReadOnlyList<ParameterAuthoringEntry> workspaceEntries =
                ParameterWorkspace.BuildEntries(
                    out IReadOnlyList<string> workspaceErrors);
            catalog = GameEventProjectAuthoringCatalog.Load(
                GetSelectedEventCatalog(),
                workspaceEntries,
                workspaceErrors);
            parameterUsageIndex = null;
            parameterUsageSignature = null;
            commandReferences = null;
            commandReferenceSignature = null;
            EffectCommandArgumentOptionCatalog.InvalidateOptions();
            if (!showStatus)
            {
                return;
            }

            string message =
                $"已重新整理選項：{catalog.TriggerTimings.Count} 個觸發時機、" +
                $"{catalog.Parameters.Count} 個參數、{catalog.Commands.Count} 個指令。";
            if (catalog.Warnings.Count > 0)
            {
                message += "\n" + string.Join("\n", catalog.Warnings);
            }
            if (catalog.Errors.Count > 0)
            {
                message += "\n" + string.Join("\n", catalog.Errors);
            }

            SetStatus(
                message,
                catalog.Errors.Count > 0
                    ? MessageType.Error
                    : catalog.Warnings.Count == 0
                        ? MessageType.Info
                        : MessageType.Warning);
        }

        private void RefreshCommandDrafts()
        {
            ifConditionCaches.Clear();
            try
            {
                commandDrafts = GameEventCommandDraftCodec.Parse(session.Commands);
            }
            catch (Exception exception)
            {
                commandDrafts = new List<GameEventCommandDraft>();
                SetStatus("無法在結構化編輯器中開啟指令：" + exception.Message, MessageType.Error);
            }
        }

        private void RefreshConditionDrafts()
        {
            try
            {
                conditionRoot = GameEventConditionDraftCodec.Parse(session.Condition);
                conditionEditorError = null;
            }
            catch (Exception exception)
            {
                conditionRoot = new GameEventConditionGroupDraft();
                conditionEditorError = exception.Message;
                SetStatus(
                    "無法在結構化編輯器中開啟條件：" + exception.Message,
                    MessageType.Error);
            }
        }

        private void EnsureCatalog()
        {
            if (catalog == null)
            {
                RefreshCatalog(false);
            }
        }

        private void EnsureParameterUsageIndex()
        {
            EnsureCatalog();
            string signature = BuildCatalogUsageSignature();
            if (parameterUsageIndex != null &&
                string.Equals(
                    parameterUsageSignature,
                    signature,
                    StringComparison.Ordinal))
            {
                return;
            }

            parameterUsageIndex = GameEventParameterUsageIndex.Build(
                selectedEventCatalog,
                catalog.Commands,
                CreateOpenUsageDocument());
            parameterUsageSignature = signature;
        }

        private void EnsureCommandReferences()
        {
            EnsureCatalog();
            string signature = BuildCatalogUsageSignature() + "\u001f" +
                (session?.DocumentGuid ?? string.Empty);
            if (commandReferences != null &&
                string.Equals(
                    commandReferenceSignature,
                    signature,
                    StringComparison.Ordinal))
            {
                return;
            }

            List<string> warnings = new List<string>();
            commandReferences = GameEventReferenceFinder.FindCommandReferences(
                session?.DocumentGuid,
                GameEventReferenceFinder.LoadCatalogDocuments(
                    selectedEventCatalog,
                    CreateOpenUsageDocument(),
                    warnings),
                catalog.Commands,
                warnings);
            commandReferenceWarnings = warnings;
            commandReferenceSignature = signature;
        }

        /// <summary>事件目錄與開啟中事件的內容；改變時需要重建引用索引。</summary>
        private string BuildCatalogUsageSignature()
        {
            return string.Join(
                "\u001f",
                selectedEventCatalog == null
                    ? string.Empty
                    : selectedEventCatalog.GetInstanceID().ToString(
                        CultureInfo.InvariantCulture),
                session?.AssetPath ?? string.Empty,
                session?.DisplayName ?? string.Empty,
                session?.Condition ?? string.Empty,
                session?.Commands ?? string.Empty,
                selectedEventCatalog == null
                    ? string.Empty
                    : string.Join(
                        ",",
                        selectedEventCatalog.Files.Select(asset =>
                            asset == null
                                ? "missing"
                                : asset.GetInstanceID().ToString(
                                    CultureInfo.InvariantCulture))));
        }

        private OpenGameEventUsageDocument CreateOpenUsageDocument()
        {
            if (session == null || (!session.HasOpenFile && !session.IsDirty))
            {
                return null;
            }

            return new OpenGameEventUsageDocument(
                eventAsset: AssetDatabase.LoadAssetAtPath<TextAsset>(session.AssetPath),
                assetPath: session.AssetPath,
                displayName: session.DisplayName,
                condition: session.Condition,
                commands: session.Commands);
        }

        private bool MatchesParameterSearch(
            ParameterAuthoringEntry entry,
            IReadOnlyList<string> terms)
        {
            IReadOnlyList<GameEventParameterReference> references =
                parameterUsageIndex.Find(entry.Definition.Key);
            return terms.All(term =>
                ContainsSearchTerm(entry.Definition.Key, term) ||
                ContainsSearchTerm(entry.Definition.DisplayName, term) ||
                ContainsSearchTerm(entry.Definition.Type.ToString(), term) ||
                references.Any(reference =>
                    ContainsSearchTerm(reference.EventDisplayName, term) ||
                    ContainsSearchTerm(reference.AssetPath, term) ||
                    ContainsSearchTerm(reference.FormatUsage(), term)));
        }

        private static bool ContainsSearchTerm(string value, string term)
        {
            return (value ?? string.Empty).IndexOf(
                term,
                StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OpenParameterReference(GameEventParameterReference reference)
        {
            if (SameAssetPath(session?.AssetPath, reference.AssetPath) ||
                reference.EventAsset == null)
            {
                selectedTab = EditorTab.GameEvent;
                return;
            }

            OpenCatalogEvent(reference.EventAsset);
        }

        private static bool SameAssetPath(string left, string right)
        {
            return string.Equals(
                (left ?? string.Empty).Replace('\\', '/'),
                (right ?? string.Empty).Replace('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }

        private void SetStatus(
            string message,
            MessageType messageType,
            GameEventCommandDraft errorCommand = null)
        {
            statusCommand = errorCommand;
            statusScrollPosition = Vector2.zero;
            statusMessage = message;
            statusType = messageType;
            Repaint();
        }

        private void SyncUnsavedState()
        {
            hasUnsavedChanges =
                (session != null && session.IsDirty) ||
                ParameterWorkspace.HasUnsavedChanges;
        }

        private static string FormatCommandLabel(EffectCommandDescriptor descriptor)
        {
            return string.IsNullOrWhiteSpace(descriptor.Category)
                ? descriptor.DisplayName
                : descriptor.Category + " / " + descriptor.DisplayName;
        }

        private static void DrawCategoryColorSwatch(Color color)
        {
            Rect swatchRect = GUILayoutUtility.GetRect(
                5f,
                16f,
                GUILayout.Width(5f),
                GUILayout.Height(16f));
            swatchRect.y += 1f;
            swatchRect.height -= 2f;
            EditorGUI.DrawRect(swatchRect, color);
        }

        private static EditorGUILayout.VerticalScope BeginCommandCard(
            bool hasCategoryColor,
            Color categoryColor)
        {
            Color previousBackgroundColor = GUI.backgroundColor;
            if (hasCategoryColor)
            {
                Color opaqueCategoryColor = new Color(
                    categoryColor.r,
                    categoryColor.g,
                    categoryColor.b,
                    1f);
                GUI.backgroundColor = Color.Lerp(
                    Color.white,
                    opaqueCategoryColor,
                    Mathf.Clamp01(categoryColor.a));
            }

            var scope = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            GUI.backgroundColor = previousBackgroundColor;
            return scope;
        }

        private static string FormatCommandParameterLabel(
            EffectCommandParameterDefinition parameter)
        {
            string kind;
            switch (parameter.Kind)
            {
                case EffectCommandParameterKind.Literal: kind = "固定值"; break;
                case EffectCommandParameterKind.NumberExpression: kind = "數值／公式"; break;
                case EffectCommandParameterKind.ConditionExpression: kind = "條件公式"; break;
                case EffectCommandParameterKind.ParameterKey: kind = "參數鍵"; break;
                case EffectCommandParameterKind.ParameterValue: kind = "參數值"; break;
                case EffectCommandParameterKind.TextKey: kind = "文字鍵"; break;
                case EffectCommandParameterKind.AssetKey: kind = "資源鍵"; break;
                default: kind = parameter.Kind.ToString(); break;
            }

            return $"{parameter.Name}　·　{kind}";
        }

    }
}
