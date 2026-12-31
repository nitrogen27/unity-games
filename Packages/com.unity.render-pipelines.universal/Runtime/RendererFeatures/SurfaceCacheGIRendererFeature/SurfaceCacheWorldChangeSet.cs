#if SURFACE_CACHE_SUPPORTED || UNITY_EDITOR

using System;
using System.Collections.Generic;
using Unity.Collections;

namespace UnityEngine.Rendering.Universal
{
    sealed class SurfaceCacheWorldChangeSet
    {
        // A camera's cached transport belongs to one exact scene state. Camera
        // motion is not a scene change; moved/disabled emitters and occluders are.
        public bool HasGeometryOrLightChanges =>
            MeshRendererTransformChangedIds.Length != 0 || MeshRendererChangedList.Count != 0 ||
            MeshRendererDestroyedList.Length != 0 || MeshDestroyedList.Length != 0 ||
            LightChangedList.Count != 0 || LightDestroyedList.Length != 0 ||
            EntityInstanceChangedList.Length != 0 || EntityInstanceMaterialList.Length != 0 ||
            EntityInstanceTransformChangedList.Length != 0 || EntityInstanceDestroyedList.Length != 0
#if ENABLE_TERRAIN_MODULE
            || TerrainTransformChangedList.Count != 0 || TerrainChangedList.Count != 0 ||
            TerrainDestroyedList.Length != 0 || TerrainDataChangedList.Count != 0
#endif
            ;

        // Ids and matrices as the dispatcher produced them; parallel arrays, same length.
        public NativeArray<EntityId> MeshRendererTransformChangedIds { get; set; }
        public NativeArray<Matrix4x4> MeshRendererTransformChangedLocalToWorlds { get; set; }
        public IReadOnlyList<Object> MeshRendererChangedList { get; set; } = Array.Empty<Object>();
        public NativeArray<EntityId> MeshRendererDestroyedList { get; set; }

        public IReadOnlyList<Component> LightTransformChangedList { get; set; } = Array.Empty<Component>();
        public IReadOnlyList<Object> LightChangedList { get; set; } = Array.Empty<Object>();
        public NativeArray<EntityId> LightDestroyedList { get; set; }

        public IReadOnlyList<Object> MaterialChangedList { get; set; } = Array.Empty<Object>();

        public NativeArray<EntityId> MeshDestroyedList { get; set; }

        public NativeArray<SurfaceCacheEntityInstanceRecord> EntityInstanceChangedList { get; set; }
        public NativeArray<SurfaceCacheSubMeshMaterial> EntityInstanceMaterialList { get; set; }
        public NativeArray<SurfaceCacheEntityTransformRecord> EntityInstanceTransformChangedList { get; set; }
        public NativeArray<EntityId> EntityInstanceDestroyedList { get; set; }

#if ENABLE_TERRAIN_MODULE
        public IReadOnlyList<Component> TerrainTransformChangedList { get; set; } = Array.Empty<Component>();
        public IReadOnlyList<Object> TerrainChangedList { get; set; } = Array.Empty<Object>();
        public NativeArray<EntityId> TerrainDestroyedList { get; set; }
        public IReadOnlyList<Object> TerrainDataChangedList { get; set; } = Array.Empty<Object>();
#endif
    }
}

#endif

