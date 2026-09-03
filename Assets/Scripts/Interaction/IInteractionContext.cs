using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Caelix;
using Caelix.Client;
using Caelix.Utils;

namespace Titania.Interaction
{
    /// <summary>
    /// What a tool may see and do. Implemented by <see cref="TitaniaRayCast"/>. Every read comes from
    /// the client replica and every write goes out as a command through the client; tools never
    /// touch server data.
    /// </summary>
    public interface IInteractionContext
    {
        /// <summary>The current frame's ray hit. The other hit members are valid only when true.</summary>
        bool HasHit { get; }

        int3 Hit { get; }

        int3 HitNormal { get; }

        VoxelEntity HitTarget { get; }

        EntityView HitView { get; }

        /// <summary>The client every write goes through. Null before the host is initialized.</summary>
        CaelixClient Client { get; }

        ushort WorldId { get; }

        /// <summary>Every replicated view, in spawn order. May be null before the host is initialized.</summary>
        IReadOnlyList<EntityView> Views { get; }

        Camera Camera { get; }

        ushort HandBlock { get; }

        /// <summary>Player input is live only when nothing else has taken the controls.</summary>
        bool AcceptsPlayerInput { get; }

        Ray CenterCameraRay();

        Guid128 NewGuid();

        /// <summary>
        /// Asks the server for a new entity with a client-chosen guid; voxel writes may follow
        /// immediately. The name is applied to the view object when the spawn comes back.
        /// </summary>
        void SpawnEntity(Guid128 guid, RigidTransform pose, bool isStatic, string name);

        /// <summary>Short HUD feedback.</summary>
        void Announce(string message);

        /// <summary>Raises the host's BlockPicked event (the hand inventory listens).</summary>
        void NotifyBlockPicked(Block block);

        /// <summary>Forces the cursor preview to rebuild next frame.</summary>
        void InvalidateCursorPreview();
    }
}
