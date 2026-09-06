using System;
using System.Collections.Generic;
using Titania;
using Unity.Collections;
using UnityEngine;
using Caelix;
using Caelix.Rendering.Meshing;
using Caelix.Simulation;
using Titania.Interaction;
using Vector3 = System.Numerics.Vector3;

namespace Dynamics
{
    public class TitaniaCore : MonoBehaviour
    {
        private CaelixHost host;
        private CaelixWorld world;
        private ChimeAudioSystem chimeAudio;
        // private CaelixRenderer renderer;
        // private VoxelMeshRendererComponent meshingRenderer;
        // private VoxelRayCast rayCaster;

        [SerializeField] private bool doTick = false;

        [Header("Motor Wires")]
        [Tooltip("Impulse magnitude applied to a body per motor-wire voxel each time current arrives " +
                 "(rising edge). Keep it small; net thrust scales with how many motor voxels fire.")]
        [SerializeField, UnityEngine.Min(0f)] private float motorImpulse = 0.02f;

        [Tooltip("Logs per-tick motor-wire diagnostics (how many fired, how many were applied, and why " +
                 "any were dropped). Use this to confirm motors are firing.")]
        [SerializeField] private bool debugMotor;

        [Header("Wireworld Chimes")]
        [Tooltip("Frequency of the zero-ratio note, in hertz. The default is concert A4.")]
        [SerializeField, UnityEngine.Min(1f)] private float chimeBaseFrequency = 440f;

        [Tooltip("FM synthesis controls for Wireworld chime notes. Modulator Ratio and Modulation Index control the timbre.")]
        [SerializeField] private FmInstrumentSettings chimeInstrument = FmInstrumentSettings.BasicChime;

        [Header("Plants (grass / flower)")]
        [Tooltip("Chance that each newly grown grass voxel is flower-capable (GrowFlower = 1). Flowers " +
                 "then bloom in sheltered air pockets beside such grass. Live-tunable while playing.")]
        [SerializeField, Range(0f, 1f)] private float flowerProbability = 0.1f;

        [Tooltip("Fraction of a Voxel Fern's mature frond voxels that speckle into FLOWER leaflets. " +
                 "Plant a PLANT block to seed a fern; it grows itself. Live-tunable while playing.")]
        [SerializeField, Range(0f, 1f)] private float fernLeafletChance = 0.15f;

        [Tooltip("Voxel Fern openness: per-node chance each of the 8 frond directions sheds a frond. " +
                 "Lower = sparser / feathier / more open; higher = denser / bushier. Live-tunable.")]
        [SerializeField, Range(0f, 1f)] private float fernFrondDensity = 0.3f;

        private WireWorld wireWorld;
        private PlantWorld plantWorld;
        private FernWorld fernWorld;

        void Start()
        {
            host = CaelixHost.Current;
            if (host == null)
            {
                Debug.LogError("TitaniaCore: no CaelixHost in the scene.", this);
                return;
            }

            host.EnsureInitialized();
            world = host.World;

            // Titania's own command, query, and event types. Registered before anything sends one,
            // and before the chime handler below, so ids agree on both ends.
            TitaniaNetTypes.EnsureRegistered(host);
            // renderer = FindFirstObjectByType<CaelixRenderer>();
            // meshingRenderer = FindFirstObjectByType<VoxelMeshRendererComponent>();
            // rayCaster = FindFirstObjectByType<VoxelRayCast>();


            // Chimes are server events; the audio system is client-side and listens for them.
            chimeAudio = new ChimeAudioSystem(chimeBaseFrequency, chimeInstrument);
            host.Client.RegisterEvent<ChimeNoteEvent>((worldId, note) => chimeAudio.Play(note.Meta, note.WorldPosition));

            wireWorld = new WireWorld(world, motorImpulse);
            world.AutomataStage.RegisterHook(wireWorld);

            // plantWorld = new PlantWorld(Blocks.GRASS.id, Blocks.FLOWER.id, flowerProbability);
            // world.AutomataStage.RegisterHook(plantWorld);

            // fernWorld = new FernWorld(Blocks.PLANT.id, Blocks.FLOWER.id, fernLeafletChance, fernFrondDensity);
            // world.AutomataStage.RegisterHook(fernWorld);
        }

        // TODO: FIXME: Implement proper input handling and change ticking to FixedUpdate
        // public void FixedUpdate()
        public void Update()
        {
            // Keep the motor settings live-tunable from the inspector while playing.
            if (wireWorld != null)
            {
                wireWorld.MotorImpulse = motorImpulse;
                wireWorld.DebugMotor = debugMotor;
                chimeAudio?.SetInstrument(chimeBaseFrequency, chimeInstrument);
                chimeAudio?.Update();
            }

            if (plantWorld != null)
            {
                plantWorld.FlowerProbability = flowerProbability;
            }

            if (fernWorld != null)
            {
                fernWorld.LeafletChance = fernLeafletChance;
                fernWorld.FrondDensity = fernFrondDensity;
            }
        }

        private void OnDestroy()
        {
            wireWorld?.Dispose();
            wireWorld = null;
        }

        // private List<VoxelCollisionSolver.ContactPoint> contacts = new();
        
        // private void FixedUpdate()
        // {
        //     var nativeBuf = new NativeList<VoxelCollisionSolver.ContactPoint>(Allocator.TempJob);
            
        //     // Collision test
        //     for (int i = 0; i < world.AllEntities.Count; i++)
        //     {
        //         var entity = world.AllEntities[i]; 
        //         for (int j = i+1; j < world.AllEntities.Count; j++)
        //         {
        //             var otherEntity = world.AllEntities[j];
        //             // entity.TestCollision(otherEntity, contacts, nativeBuf);
        //         }
        //     }

        //     nativeBuf.Dispose();
        // }
    }
}
