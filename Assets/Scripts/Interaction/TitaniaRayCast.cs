using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;
using Caelix.Utils;

namespace Titania.Interaction
{
    /// <summary>
    /// Titania's voxel interaction tools.
    ///
    /// Every read comes from the client replica (<see cref="EntityView"/>), and every write is a
    /// command sent through <see cref="CaelixClient"/>. Nothing here touches server data, so the
    /// tools behave the same in Host role and against a remote server.
    ///
    /// This component is only the host: it raycasts, owns the list of tool assets, instantiates a
    /// runtime copy of each, dispatches input to the selected one, and draws the cursor preview.
    /// Each tool owns its own state.
    ///
    /// Adding a tool: write a subclass of <see cref="InteractionTool"/> in <c>Tools/</c>, create its
    /// asset from the Create menu, and drag that asset into the Tools list on this component. No
    /// other code changes are needed; the inventory and the HUD read names, icons, colours and
    /// hints from the asset.
    /// </summary>
    public class TitaniaRayCast : VoxelRayCast, IInteractionContext
    {
        [Header("Tools")]
        [Tooltip("Tool assets in hotkey and Tab order. Each is instantiated at runtime, so per-tool " +
                 "state never touches the asset. Null entries are skipped.")]
        [SerializeField] private List<InteractionTool> toolAssets = new();

        [Tooltip("Index into Tools selected at start.")]
        [SerializeField, Min(0)] private int initialToolIndex;

        [Tooltip("Optional authoring convenience: the main world entity. On Start its VoxelEntity.IsProtected " +
                 "flag is set true, which is what actually protects it (and persists through save/load). " +
                 "Protection is keyed by the per-entity flag, not this reference, so it survives a /load.")]
        [SerializeField] private VoxelEntity protectedWorldEntity;

        // Runtime copies of the tool assets, in list order. Built lazily by EnsureTools.
        private InteractionTool[] tools;
        private int selectedIndex = -1;

        // Scripted (cutscene) control. Turning player input off does not disable this component,
        // because a scripted drag must keep running while the player has no controls.
        private bool playerInputEnabled = true;

        // The shape stamp and the paste preview share one mesh renderer; which of them fills it is
        // decided per frame by the selected tool.
        private VoxelCursorPreview cursorPreview;

        // Names for entities the tools asked the server to create. The client spawns the view
        // object when the spawn message comes back, and that is where the name can be applied.
        private readonly Dictionary<Guid128, string> pendingViewNames = new();
        private ClientWorld subscribedClientWorld;

        // Guids for entities the tools spawn. The client picks them so that the voxel writes can
        // be sent in the same frame as the spawn command.
        private static Unity.Mathematics.Random spawnRandom =
            new((uint)(DateTime.Now.Ticks & 0xFFFFFFFF) | 1u);

        /// <summary>Every runtime tool instance, in list order.</summary>
        public IReadOnlyList<InteractionTool> Tools
        {
            get
            {
                EnsureTools();
                return tools;
            }
        }

        /// <summary>The tool clicks are dispatched to. Null when the list is empty.</summary>
        public InteractionTool SelectedTool
        {
            get
            {
                EnsureTools();
                return selectedIndex >= 0 && selectedIndex < tools.Length ? tools[selectedIndex] : null;
            }
        }

        /// <summary>Index of <see cref="SelectedTool"/> in <see cref="Tools"/>, or -1.</summary>
        public int SelectedToolIndex => selectedIndex;

        /// <summary>
        /// Whether the player may drive the tools. Turning it off is how a cutscene takes the tools
        /// away without disabling the component — a scripted drag must keep running, and the
        /// component's own OnDisable would drop it.
        /// </summary>
        public bool PlayerInputEnabled
        {
            get => playerInputEnabled;
            set
            {
                if (playerInputEnabled == value)
                {
                    return;
                }

                playerInputEnabled = value;

                if (value || tools == null)
                {
                    return;
                }

                foreach (InteractionTool tool in tools)
                {
                    tool.OnPlayerInputLost();
                }
            }
        }

        /// <summary>
        /// Hides the voxel cursor preview without changing the selected tool. A cutscene turns this
        /// on so the 3D cursor does not sit in the middle of a shot; the drag spring is a separate
        /// visual and stays visible.
        /// </summary>
        public bool CursorPreviewSuppressed { get; set; }

        /// <summary>Player input is live only when nothing else has taken the controls.</summary>
        public bool AcceptsPlayerInput => playerInputEnabled && !DevConsole.IsOpen;

        /// <summary>
        /// Raised when a tool's pick (middle mouse) reads a voxel. Listeners (e.g. the hand
        /// inventory) decide what to do with it — the tools themselves no longer own block selection.
        /// </summary>
        public event Action<Block> BlockPicked;

        /// <summary>
        /// Raised after a player interaction so the HUD can show short, local feedback.
        /// </summary>
        public event Action<string> OperationPerformed;

        /// <summary>Raised when the selected tool changes, with the newly selected tool.</summary>
        public event Action<InteractionTool> ToolSelected;

        #region Tool list

        /// <summary>
        /// Builds the runtime tool instances on first use.
        ///
        /// Lazy rather than done in a lifecycle method, because other components call in from their
        /// own Start before ours may have run — and because the base class owns Awake.
        /// </summary>
        private void EnsureTools()
        {
            if (tools != null)
            {
                return;
            }

            var instances = new List<InteractionTool>(toolAssets.Count);
            foreach (InteractionTool asset in toolAssets)
            {
                if (asset == null)
                {
                    Debug.LogWarning("An empty entry in the interaction tool list was skipped.", this);
                    continue;
                }

                InteractionTool instance = Instantiate(asset);
                instance.name = asset.name;
                instance.hideFlags = HideFlags.DontSave;
                instance.Bind(this);
                instances.Add(instance);
            }

            tools = instances.ToArray();

            if (tools.Length > 0)
            {
                SelectTool(Mathf.Clamp(initialToolIndex, 0, tools.Length - 1));
            }
        }

        /// <summary>The first runtime instance of <typeparamref name="T"/>, or null when none is listed.</summary>
        public T GetTool<T>() where T : InteractionTool
        {
            EnsureTools();

            foreach (InteractionTool tool in tools)
            {
                if (tool is T typed)
                {
                    return typed;
                }
            }

            return null;
        }

        /// <summary>Selects a tool by index. False when the index is outside the list.</summary>
        public bool SelectTool(int index)
        {
            EnsureTools();

            if (tools == null || index < 0 || index >= tools.Length)
            {
                return false;
            }

            if (index == selectedIndex)
            {
                return true;
            }

            SelectedTool?.OnDeselected();
            selectedIndex = index;
            InteractionTool selected = tools[index];
            selected.OnSelected();
            ToolSelected?.Invoke(selected);
            return true;
        }

        /// <summary>Selects a runtime tool instance. False when it is not one of ours.</summary>
        public bool SelectTool(InteractionTool tool)
        {
            EnsureTools();

            if (tool == null || tools == null)
            {
                return false;
            }

            for (int i = 0; i < tools.Length; i++)
            {
                if (tools[i] == tool)
                {
                    return SelectTool(i);
                }
            }

            return false;
        }

        #endregion

        #region Boundary helpers

        /// <summary>The client every write goes through. Null before the host is initialized.</summary>
        private CaelixClient Client => targetWorld != null ? targetWorld.Client : null;

        private ushort WorldId =>
            targetWorld != null && targetWorld.ClientWorld != null ? targetWorld.ClientWorld.Id : (ushort)0;

        /// <summary>Every replicated view, in spawn order. Read-only; no list is copied.</summary>
        private IReadOnlyList<EntityView> Views =>
            targetWorld != null && targetWorld.ClientWorld != null ? targetWorld.ClientWorld.Views : null;

        private static Guid128 NewGuid() => Guid128.Random(ref spawnRandom);

        /// <summary>
        /// Asks the server for a new entity with a guid this client chose, and remembers the name to
        /// put on the view object when the spawn comes back. Voxel writes may be sent immediately.
        /// </summary>
        private void SpawnEntity(Guid128 guid, RigidTransform pose, bool isStatic, string name)
        {
            pendingViewNames[guid] = name;
            Client.SpawnEntity(guid, pose, isStatic, hasBody: true, WorldId);
        }

        private void OnViewSpawned(EntityView view)
        {
            if (pendingViewNames.Remove(view.Guid, out string name) && view.Component != null)
            {
                view.Component.gameObject.name = name;
            }
        }

        private Ray CenterCameraRay()
        {
            return mainCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0.0f));
        }

        private void Announce(string message)
        {
            OperationPerformed?.Invoke(message);
        }

        #endregion

        #region IInteractionContext

        bool IInteractionContext.HasHit => hitted;

        int3 IInteractionContext.Hit => hit;

        int3 IInteractionContext.HitNormal => hitNormal;

        VoxelEntity IInteractionContext.HitTarget => hitTarget;

        EntityView IInteractionContext.HitView => hitView;

        CaelixClient IInteractionContext.Client => Client;

        ushort IInteractionContext.WorldId => WorldId;

        IReadOnlyList<EntityView> IInteractionContext.Views => Views;

        Camera IInteractionContext.Camera => mainCamera;

        ushort IInteractionContext.HandBlock => handblock;

        Ray IInteractionContext.CenterCameraRay() => CenterCameraRay();

        Guid128 IInteractionContext.NewGuid() => NewGuid();

        void IInteractionContext.SpawnEntity(Guid128 guid, RigidTransform pose, bool isStatic, string name) =>
            SpawnEntity(guid, pose, isStatic, name);

        void IInteractionContext.Announce(string message) => Announce(message);

        void IInteractionContext.NotifyBlockPicked(Block block) => BlockPicked?.Invoke(block);

        void IInteractionContext.InvalidateCursorPreview() => cursorPreview?.Invalidate();

        #endregion

        #region Unity lifecycle

        private void Start()
        {
            // Seed the persistent per-entity flag from the (optional) scene reference. After this,
            // protection is driven entirely by VoxelEntity.IsProtected, which is saved into the .cxw
            // and restored on load — so the protected world stays protected across a save/load cycle
            // even though loading spawns brand-new GameObjects that this reference can't point at.
            if (protectedWorldEntity != null)
            {
                protectedWorldEntity.IsProtected = true;
            }

            // The engine's single-cube marker cannot describe a shaped stamp or a pasted entity,
            // so the mesh preview below replaces it outright.
            if (pointed != null)
            {
                pointed.gameObject.SetActive(false);
                pointed = null;
            }

            TitaniaNetTypes.EnsureRegistered(targetWorld);

            if (targetWorld != null && targetWorld.ClientWorld != null)
            {
                subscribedClientWorld = targetWorld.ClientWorld;
                subscribedClientWorld.ViewSpawned += OnViewSpawned;
            }

            EnsureTools();
        }

        private void Update()
        {
            EnsureTools();

            bool inputLive = AcceptsPlayerInput;
            for (int i = 0; i < tools.Length; i++)
            {
                tools[i].OnTick(i == selectedIndex, inputLive);
            }
        }

        // The base class raycasts in LateUpdate; the preview must be rebuilt from that same frame's
        // hit, so it hooks in right after. The base call is explicit because this method hides it.
        public new void LateUpdate()
        {
            base.LateUpdate();
            UpdateCursorPreview();
        }

        private void OnDisable()
        {
            if (tools != null)
            {
                foreach (InteractionTool tool in tools)
                {
                    tool.OnHostDisabled();
                }
            }

            cursorPreview?.Hide();
        }

        private void OnDestroy()
        {
            if (subscribedClientWorld != null)
            {
                subscribedClientWorld.ViewSpawned -= OnViewSpawned;
                subscribedClientWorld = null;
            }

            if (tools != null)
            {
                foreach (InteractionTool tool in tools)
                {
                    tool.Unbind();
                    Destroy(tool);
                }

                tools = null;
            }

            cursorPreview?.Dispose();
            cursorPreview = null;
        }

        #endregion

        #region Input dispatch

        protected override void HandleLeftClick()
        {
            if (!AcceptsPlayerInput)
            {
                return;
            }

            SelectedTool?.OnLeftClick();
        }

        protected override void HandleRightClick()
        {
            if (!AcceptsPlayerInput)
            {
                return;
            }

            SelectedTool?.OnRightClick();
        }

        protected override void HandleMiddleClick()
        {
            if (!AcceptsPlayerInput)
            {
                return;
            }

            SelectedTool?.OnMiddleClick();
        }

        #endregion

        #region Cursor preview

        /// <summary>
        /// Rebuilds the voxel cursor for the selected tool. Every preview shares one mesh; the
        /// preview itself skips the rebuild when nothing that shapes it has changed.
        /// </summary>
        private void UpdateCursorPreview()
        {
            cursorPreview ??= new VoxelCursorPreview(transform);

            InteractionTool tool = SelectedTool;
            if (tool == null || !AcceptsPlayerInput || CursorPreviewSuppressed ||
                !hitted || hitTarget == null || hitView == null)
            {
                cursorPreview.Hide();
                return;
            }

            bool visible = tool.BuildCursorPreview(cursorPreview);

            if (visible)
            {
                cursorPreview.Show(hitTarget.transform);
            }
            else
            {
                cursorPreview.Hide();
            }
        }

        #endregion
    }
}
