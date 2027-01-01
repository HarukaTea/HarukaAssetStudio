using System;
using System.Collections.Generic;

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

        public bool HasModel() => AnyInHierarchy(HasMesh, keptOnly: false);

        public bool HasVfx() => AnyInHierarchy(HasVfxComponent, keptOnly: true);

        private bool AnyInHierarchy(Func<GameObject, bool> matches, bool keptOnly)
        {
            if (m_Transform == null) return false;

            // Linked transforms can have a missing owner, shared descendants or a cycle.
            // Inspect each transform once and keep looking below an unresolved owner.
            var visited = new HashSet<Transform>();
            var pending = new Stack<Transform>();
            pending.Push(m_Transform);
            while (pending.TryPop(out var current))
            {
                if (!visited.Add(current)) continue;
                if (Resolve(current.m_GameObject, out var owner) && matches(owner)) return true;
                if (current.m_Children == null) continue;
                for (int i = current.m_Children.Count - 1; i >= 0; i--)
                {
                    if (Resolve(current.m_Children[i], out var child)) pending.Push(child);
                }
            }
            return false;

            bool Resolve<T>(PPtr<T> pointer, out T value) where T : Object
            {
                value = null;
                if (pointer == null) return false;
                return keptOnly ? pointer.TryGetKept(out value) : pointer.TryGet(out value);
            }
        }

        private static bool HasVfxComponent(GameObject go)
        {
            if (go.m_Components == null) return false;
            foreach (var component in go.m_Components)
            {
                if (component != null && component.TryResolveTarget(out var file, out var pathID) &&
                    file.TryGetObjectInfo(pathID, out var info))
                {
                    var type = SerializedFile.ResolveClassID(info.classID);
                    if (type is ClassIDType.ParticleSystem or ClassIDType.ParticleSystemRenderer or ClassIDType.TrailRenderer or ClassIDType.LineRenderer)
                        return true;
                }
            }
            return false;
        }

        private static bool HasMesh(GameObject go)
        {
            if (go.m_MeshRenderer?.m_GameObject is { } owner && owner.TryGet(out var target) &&
                target.m_MeshFilter?.m_Mesh?.TryGet(out _) == true)
                return true;
            return go.m_SkinnedMeshRenderer?.m_Mesh?.TryGet(out _) == true;
        }
    }
}
