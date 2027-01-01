using System;

namespace HarukaStudio
{
    public sealed class PPtr<T> : IYAMLExportable where T : Object
    {
        public int m_FileID;
        public long m_PathID;

        private SerializedFile assetsFile;
        
        public string Name => TryGet(out var obj) ? obj.Name : string.Empty;

        public PPtr(int m_FileID,  long m_PathID, SerializedFile assetsFile)
        {
            this.m_FileID = m_FileID;
            this.m_PathID = m_PathID;
            this.assetsFile = assetsFile;
        }

        public PPtr(ObjectReader reader)
        {
            m_FileID = reader.ReadInt32();
            m_PathID = reader.m_Version < SerializedFileFormatVersion.Unknown_14 ? reader.ReadInt32() : reader.ReadInt64();
            assetsFile = reader.assetsFile;
        }

        public YAMLNode ExportYAML(int[] version)
        {
            var node = new YAMLMappingNode();
            node.Style = MappingStyle.Flow;
            // The binary file index selects an external file, while the YAML
            // fileID identifies the target object within that file.
            node.Add("fileID", IsNull ? 0L : m_PathID);
            if (!IsNull && m_FileID > 0 && assetsFile?.m_Externals is { } files &&
                m_FileID <= files.Count && files[m_FileID - 1] is { } file && file.guid != Guid.Empty)
            {
                node.Add("guid", file.GetUnityGuid(assetsFile.reader.Endian));
                node.Add("type", file.type);
            }
            return node;
        }

        public bool TryResolveTarget(out SerializedFile sourceFile, out long pathID)
        {
            pathID = m_PathID;
            sourceFile = null;
            if (IsNull || assetsFile == null)
                return false;

            if (m_FileID == 0)
            {
                sourceFile = assetsFile;
                return true;
            }

            if (assetsFile.m_Externals is not { } files || m_FileID > files.Count ||
                files[m_FileID - 1] is not { } external)
                return false;

            sourceFile = assetsFile.assetsManager?.ResolveExternal(assetsFile, external);
            return sourceFile != null;
        }

        public bool TryGetKept<T2>(out T2 result) where T2 : Object
        {
            if (TryResolveTarget(out var sourceFile, out var pathID) &&
                sourceFile.TryGetKeptObject(pathID, out var obj) && obj is T2 variable)
            {
                result = variable;
                return true;
            }
            result = null;
            return false;
        }

        public bool TryGet(out T result) => TryGet<T>(out result);

        public bool TryGet<T2>(out T2 result) where T2 : Object
        {
            if (TryResolveTarget(out var sourceFile, out var pathID) &&
                sourceFile.TryGetObject(pathID, out var obj) && obj is T2 variable)
            {
                result = variable;
                return true;
            }

            result = null;
            return false;
        }

        public void Set(T m_Object)
        {
            if (m_Object == null)
            {
                // The external table is shared by every pointer in the owning file.
                m_FileID = 0;
                m_PathID = 0;
                return;
            }
            if (assetsFile == null)
                throw new InvalidOperationException("Cannot assign a target without an owning serialized file.");
            var target = m_Object.assetsFile ??
                throw new ArgumentException("The target has no serialized file.", nameof(m_Object));
            if (ReferenceEquals(assetsFile, target))
            {
                m_FileID = 0;
            }
            else
            {
                if (assetsFile.assetsManager is not { } manager || assetsFile.m_Externals == null)
                    throw new InvalidOperationException("The owning file cannot resolve external references.");
                if (target.assetsManager != manager)
                    throw new ArgumentException("The target belongs to a different assets manager.", nameof(m_Object));
                var index = assetsFile.m_Externals.FindIndex(x => x != null && manager.ResolveExternal(assetsFile, x) == target);
                if (index == -1)
                {
                    assetsFile.m_Externals.Add(new FileIdentifier
                    {
                        fileName = target.fileName, pathName = target.fullName
                    });
                    m_FileID = assetsFile.m_Externals.Count;
                }
                else
                {
                    m_FileID = index + 1;
                }
            }

            m_PathID = m_Object.m_PathID;
        }

        public PPtr<T2> Cast<T2>() where T2 : Object
        {
            return new PPtr<T2>(m_FileID, m_PathID, assetsFile);
        }

        public bool IsNull => m_PathID == 0 || m_FileID < 0;
    }
}
