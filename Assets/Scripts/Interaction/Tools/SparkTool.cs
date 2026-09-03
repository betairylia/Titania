using Dynamics;
using UnityEngine;
using Caelix;
using Caelix.Client;

namespace Titania.Interaction
{
    /// <summary>
    /// Energizes wire. Either mouse button forces the pointed conductor into the WireWorld "head"
    /// state; the middle button picks, like every other tool.
    /// </summary>
    [CreateAssetMenu(menuName = "Titania/Interaction Tools/Spark", fileName = "Spark")]
    public sealed class SparkTool : InteractionTool
    {
        private VoxelWriteBatch batch;

        protected override void OnBound()
        {
            batch = new VoxelWriteBatch();
        }

        public override void OnLeftClick() => SparkBlock();

        public override void OnRightClick() => SparkBlock();

        /// <summary>
        /// Spark tool: energize the targeted wire by forcing it into the WireWorld "head" state.
        /// A freshly sparked idle chime starts from the zero ratio and applies its own operation.
        /// The write marks the brick dirty, so the spark is picked up on the next tick like any edit.
        /// </summary>
        private void SparkBlock()
        {
            EntityView hitView = Context.HitView;
            CaelixClient client = Context.Client;
            if (hitView == null || client == null)
            {
                return;
            }

            ushort id = hitView.Data.GetBlock(Context.Hit).data;

            if (!WireBits.IsConductingSubtype(WireBits.Subtype(id)))
            {
                Context.Announce("Not conductive");
                return; // air, or a non-conducting subtype (inert wire / unrelated block)
            }

            bool isWire = WireBits.IsIdle(id) || WireBits.IsTail(id) || WireBits.IsHead(id);
            if (!isWire || WireBits.IsHead(id))
            {
                Context.Announce(WireBits.IsHead(id) ? "Already sparked" : "Not conductive");
                return; // not a wire in a sparkable state, or already a head
            }

            int subtype = WireBits.Subtype(id);
            short meta = 0;
            WriteVoxelsFlags flags = WriteVoxelsFlags.None;
            if (WireBits.IsIdle(id) && WireBits.IsChimeSubtype(subtype))
            {
                meta = subtype == WireBits.CoreSubtype
                    ? ChimeMeta.Zero(add: false)
                    : ChimeMeta.ApplyPrime(ChimeMeta.Zero(add: true),
                        subtype - WireBits.FirstPrimeChimeSubtype);
                flags = WriteVoxelsFlags.WriteMeta;
            }

            ushort sparkedId = WireBits.WithState(id, WireBits.HeadGroup);
            batch.Clear();
            batch.Add(Context.Hit, sparkedId, meta);
            client.WriteVoxels(Context.HitTarget.PersistentGuid, batch.Records, flags, Context.WorldId);
            Context.Announce($"Sparked {FormatBlock(sparkedId)}");
        }

        private void Reset()
        {
            SetPresentationDefaults(
                "Spark",
                "Spark",
                "TAB\nLMB\nRMB\nMMB",
                "NEXT TOOL\nSPARK\nSPARK\nPICK");
        }
    }
}
