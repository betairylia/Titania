using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using Voxelis;
using Voxelis.Rendering.Meshing;
using Voxelis.Simulation;
using Vector3 = System.Numerics.Vector3;

namespace Dynamics
{
    public class TitaniaCore : MonoBehaviour
    {
        private VoxelisXWorld world;
        // private VoxelisXRenderer renderer;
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

        private WireWorld wireWorld;

        void Start()
        {
            world = (VoxelisXWorld)(VoxelisXWorld.instance);
            // renderer = FindFirstObjectByType<VoxelisXRenderer>();
            // meshingRenderer = FindFirstObjectByType<VoxelMeshRendererComponent>();
            // rayCaster = FindFirstObjectByType<VoxelRayCast>();

            wireWorld = new WireWorld(world, motorImpulse);
            world.automataStage.RegisterHook(wireWorld);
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