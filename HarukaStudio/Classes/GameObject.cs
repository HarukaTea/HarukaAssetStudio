using HarukaStudio;
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Text;

namespace HarukaStudio
{
    public sealed class GameObject : EditorExtension
    {
        public List<PPtr<Component>> m_Components;
        public string m_Name;

        public Transform m_Transform;
        public MeshRenderer m_MeshRenderer;
        public MeshFilter m_MeshFilter;
        public SkinnedMeshRenderer m_SkinnedMeshRenderer;
        public Animator m_Animator;
        public Animation m_Animation;

        public override string Name => m_Name;
        public GameObject(ObjectReader reader) : base(reader)
        {
            int m_Component_size = reader.ReadInt32();
            m_Components = new List<PPtr<Component>>();
            for (int i = 0; i < m_Component_size; i++)
            {
                if ((version[0] == 5 && version[1] < 5) || version[0] < 5) //5.5 down
                {
                    int first = reader.ReadInt32();
                }
                m_Components.Add(new PPtr<Component>(reader));
            }

            var m_Layer = reader.ReadInt32();
            m_Name = reader.ReadAlignedString();
        }

        public bool HasModel() => HasMesh(m_Transform, new List<bool>());

        public bool HasVfx() => m_Transform != null && HasVfxComponent(m_Transform, new HashSet<Transform>());

        private static bool HasVfxComponent(Transform transform, HashSet<Transform> visited)
        {
            if (transform == null || !visited.Add(transform))
                return false;

            if (transform.m_GameObject.TryGetKept<GameObject>(out var go) && go.m_Components != null)
            {
                foreach (var compPtr in go.m_Components)
                {
                    if (compPtr != null &&
                        compPtr.TryResolveTarget(out var sf, out var pid) &&
                        sf.TryGetObjectInfo(pid, out var oi))
                    {
                        var cid = SerializedFile.ResolveClassID(oi.classID);
                        if (cid is ClassIDType.ParticleSystem or ClassIDType.ParticleSystemRenderer or ClassIDType.TrailRenderer or ClassIDType.LineRenderer)
                            return true;
                    }
                }
            }

            if (transform.m_Children != null)
            {
                foreach (var childPtr in transform.m_Children)
                {
                    if (childPtr != null && childPtr.TryGetKept<Transform>(out var child) && HasVfxComponent(child, visited))
                        return true;
                }
            }

            return false;
        }
        private static bool HasMesh(Transform m_Transform, List<bool> meshes)
        {
            try
            {
                m_Transform.m_GameObject.TryGet(out var m_GameObject);

                if (m_GameObject.m_MeshRenderer != null)
                {
                    var mesh = GetMesh(m_GameObject.m_MeshRenderer);
                    meshes.Add(mesh != null);
                }

                if (m_GameObject.m_SkinnedMeshRenderer != null)
                {
                    var mesh = GetMesh(m_GameObject.m_SkinnedMeshRenderer);
                    meshes.Add(mesh != null);
                }

                foreach (var pptr in m_Transform.m_Children)
                {
                    if (pptr.TryGet(out var child))
                        meshes.Add(HasMesh(child, meshes));
                }

                return meshes.Any(x => x == true);
            }
            catch (Exception)
            {
                Logger.Warning($"Unable to verify if {m_Transform?.Name} has meshes, skipping...");
                return false;
            }
        }

        private static Mesh GetMesh(Renderer meshR)
        {
            if (meshR is SkinnedMeshRenderer sMesh)
            {
                if (sMesh.m_Mesh.TryGet(out var m_Mesh))
                {
                    return m_Mesh;
                }
            }
            else
            {
                meshR.m_GameObject.TryGet(out var m_GameObject);
                if (m_GameObject.m_MeshFilter != null)
                {
                    if (m_GameObject.m_MeshFilter.m_Mesh.TryGet(out var m_Mesh))
                    {
                        return m_Mesh;
                    }
                }
            }

            return null;
        }
    }
}
