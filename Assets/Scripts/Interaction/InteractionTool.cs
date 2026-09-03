using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;

namespace Titania.Interaction
{
    /// <summary>
    /// One interaction tool, authored as an asset.
    ///
    /// The asset carries the configuration — the name, the icon, the control hints, and whatever
    /// numbers the tool exposes. <see cref="TitaniaRayCast"/> instantiates a runtime copy of every
    /// asset in its list, so per-instance state (a clipboard, a drag, a scratch buffer) lives on the
    /// copy and never leaks back into the asset on disk.
    ///
    /// Every read comes from the client replica through <see cref="Context"/>, and every write goes
    /// out as a command through its client. A tool never touches server data.
    /// </summary>
    public abstract class InteractionTool : ScriptableObject
    {
        [Header("Presentation")]
        [Tooltip("Name shown in HUD messages.")]
        [SerializeField] private string displayName = "Tool";

        [Tooltip("Short label in the tool list.")]
        [SerializeField] private string inventoryLabel = "Tool";

        [SerializeField] private Sprite icon;

        [SerializeField] private Color inventoryColor = Color.white;

        [Tooltip("One input per line, matched line by line with Action Hints.")]
        [SerializeField, TextArea(3, 8)] private string inputHints = string.Empty;

        [SerializeField, TextArea(3, 8)] private string actionHints = string.Empty;

        public string DisplayName => displayName;

        public string InventoryLabel => inventoryLabel;

        public Sprite Icon => icon;

        public Color InventoryColor => inventoryColor;

        public string InputHints => inputHints;

        public string ActionHints => actionHints;

        /// <summary>Neutral single-voxel marker colour shared by the tools.</summary>
        protected static readonly Color TargetColor = new(1.0f, 1.0f, 1.0f, 0.70f);

        /// <summary>The host this runtime copy is bound to. Null on the asset itself.</summary>
        protected IInteractionContext Context { get; private set; }

        internal void Bind(IInteractionContext context)
        {
            Context = context;
            OnBound();
        }

        internal void Unbind()
        {
            OnUnbound();
            Context = null;
        }

        /// <summary>Called once on the runtime copy after the host is attached. Allocate per-instance state here.</summary>
        protected virtual void OnBound()
        {
        }

        /// <summary>Called once before the runtime copy is destroyed. Release state and unsubscribe here.</summary>
        protected virtual void OnUnbound()
        {
        }

        public virtual void OnSelected()
        {
        }

        public virtual void OnDeselected()
        {
        }

        /// <summary>
        /// Every frame, for every tool in the host's list, selected or not. <paramref name="inputLive"/>
        /// is the host's AcceptsPlayerInput for this frame. Tools with always-on hotkeys or
        /// multi-frame operations (a held drag) run them here.
        /// </summary>
        public virtual void OnTick(bool selected, bool inputLive)
        {
        }

        /// <summary>Called when the player loses the controls (cutscene). Drop hand-held state; scripted state survives.</summary>
        public virtual void OnPlayerInputLost()
        {
        }

        /// <summary>Called when the host component is disabled. Drop every multi-frame operation, scripted or not.</summary>
        public virtual void OnHostDisabled()
        {
        }

        /// <summary>Clicks reach only the selected tool, only with a hit, only while input is live.</summary>
        public virtual void OnLeftClick()
        {
        }

        public virtual void OnRightClick()
        {
        }

        public virtual void OnMiddleClick() => PickBlock();

        /// <summary>
        /// Fills the cursor preview for the current hit (HasHit is true). Return false to hide the
        /// cursor. The default is one neutral marker on the pointed voxel.
        /// </summary>
        public virtual bool BuildCursorPreview(VoxelCursorPreview preview)
        {
            // Plain single-voxel highlight for the tools that act on one voxel or on a whole body.
            var key = new CursorPreviewKey(
                Context.HitTarget.GetEntityId(), Context.Hit, Context.HitNormal, 2, CursorShape.Kind, 1, 0);

            if (!preview.BeginIfChanged(key))
            {
                return true;
            }

            preview.Add(Context.Hit, TargetColor);
            preview.Build();
            return true;
        }

        /// <summary>Middle-click pick: announce the block, raise BlockPicked, and log the voxel's server-side slots.</summary>
        protected void PickBlock()
        {
            EntityView hitView = Context.HitView;
            if (hitView == null)
            {
                return;
            }

            Block block = hitView.Data.GetBlock(Context.Hit);
            // Announce the pick; the hand inventory (if present) selects the matching palette entry,
            // which is what sets handblock. Writing handblock here is pointless — the inventory
            // re-asserts its cursor's block every frame. Unstocked blocks are ignored by design.
            Context.NotifyBlockPicked(block);
            Context.Announce($"Pick {FormatBlock(block.data)}");

            CaelixClient client = Context.Client;
            if (client == null)
            {
                return;
            }

            // The local coordinate is logged because it is the one number a scripted drag needs and
            // cannot get any other way: it names a voxel in the body's own frame, which stays true
            // however the body later moves. Meta and PhysicsInfo are not replicated, so they come
            // back from the server as a voxel query.
            int3 queried = Context.Hit;
            VoxelEntity hitTarget = Context.HitTarget;
            string entityName = hitTarget.name;
            client.QueryVoxel(hitTarget.PersistentGuid, queried, 0xFFFF, reply =>
            {
                reply.TryGetSlot((SectorSlotId)SectorSlots.TitaniaSectorSlots.Meta, out Meta meta);
                reply.TryGetSlot(SectorSlotId.PhysicsInfo, out PhysicsInfo physicsInfo);
                Debug.Log(
                    $"Picked block: {block.data} | meta: {meta.data} | " +
                    $"physics: 0x{physicsInfo.data:X2} | " +
                    $"voxel {queried.x},{queried.y},{queried.z} of {entityName}");
            }, Context.WorldId);
        }

        /// <summary>
        /// Sets the presentation defaults. Subclasses call this from Unity's Reset so a menu-created
        /// asset is prefilled.
        /// </summary>
        protected void SetPresentationDefaults(
            string displayName,
            string inventoryLabel,
            string inputHints,
            string actionHints)
        {
            this.displayName = displayName;
            this.inventoryLabel = inventoryLabel;
            this.inputHints = inputHints;
            this.actionHints = actionHints;
        }

        protected static string FormatBlock(ushort id) => $"0x{id:x4}";
    }
}
