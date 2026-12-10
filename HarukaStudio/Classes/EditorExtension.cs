using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HarukaStudio
{
    public abstract class EditorExtension : Object
    {
        protected EditorExtension(ObjectReader reader) : base(reader)
        {
            ReadPrefabReferences(reader);
        }

        internal static void ReadPrefabReferences(ObjectReader reader)
        {
            if (reader.platform == BuildTarget.NoTarget)
            {
                var m_PrefabParentObject = new PPtr<EditorExtension>(reader);
                var m_PrefabInternal = new PPtr<Object>(reader); //PPtr<Prefab>
            }
        }
    }
}
