using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace HarukaStudio.FbxInterop
{
    internal sealed class FbxExporter : IDisposable
    {

        private FbxExporterContext _context;

        private readonly string _fileName;
        private readonly IImported _imported;
        private readonly Fbx.ExportOptions _exportOptions;

        internal FbxExporter(string fileName, IImported imported, Fbx.ExportOptions exportOptions)
        {
            _context = new FbxExporterContext(exportOptions, Directory.GetCurrentDirectory());
            _exportOptions = exportOptions;
            _fileName = fileName;
            _imported = imported;
        }

        ~FbxExporter()
        {
            Dispose(false);
        }

        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            Dispose(true);
            GC.SuppressFinalize(this);
        }

        public bool IsDisposed { get; private set; }

        private void Dispose(bool disposing)
        {
            if (disposing)
            {
                _context.Dispose();
            }

            IsDisposed = true;
        }

        internal void Initialize()
        {
            var is60Fps = _imported.AnimationList.Count > 0 && _imported.AnimationList[0].SampleRate.Equals(60.0f);

            _context.Initialize(_fileName, is60Fps);

            if (!_exportOptions.exportAllNodes)
            {
                var framePaths = SearchHierarchy();

                _context.SetFramePaths(framePaths);
            }
        }

        internal void ExportAll()
        {
            var meshFrames = new List<ImportedFrame>();

            ExportRootFrame(meshFrames);

            if (_imported.MeshList != null)
            {
                SetJointsFromImportedMeshes();

                PrepareMaterials();

                ExportMeshFrames(_imported.RootFrame, meshFrames);
            }
            else
            {
                SetJointsNode(_imported.RootFrame, null, true);
            }



            if (_exportOptions.exportBlendShape)
            {
                ExportMorphs();
            }

            if (_exportOptions.exportAnimations)
            {
                ExportAnimations();
            }

            ExportScene();
        }

        private void ExportMorphs()
        {
            _context.ExportMorphs(_imported.RootFrame, _imported.MorphList);
        }

        private void ExportAnimations()
        {
            _context.ExportAnimations(_imported.RootFrame, _imported.AnimationList);
        }

        private void ExportRootFrame(List<ImportedFrame> meshFrames)
        {
            _context.ExportFrame(_imported.MeshList, meshFrames, _imported.RootFrame);
        }

        private void ExportScene()
        {
            _context.ExportScene();
        }

        private void SetJointsFromImportedMeshes()
        {
            if (!_exportOptions.exportSkins)
            {
                return;
            }

            Debug.Assert(_imported.MeshList != null);

            var meshPaths = new HashSet<string>();
            var weightedBonePaths = new HashSet<string>();

            foreach (var mesh in _imported.MeshList)
            {
                if (!string.IsNullOrEmpty(mesh.Path))
                    meshPaths.Add(mesh.Path);

                var boneList = mesh.BoneList;
                if (boneList != null)
                {
                    foreach (var bone in boneList)
                    {
                        if (!string.IsNullOrEmpty(bone.Path))
                            weightedBonePaths.Add(bone.Path);
                    }
                }
            }

            var bonePaths = new HashSet<string>(weightedBonePaths);
            if (weightedBonePaths.Count > 0 && _imported.RootFrame != null)
            {
                var weightedFrames = new List<ImportedFrame>(weightedBonePaths.Count);
                foreach (var path in weightedBonePaths)
                {
                    var frame = _imported.RootFrame.FindFrameByPath(path);
                    if (frame != null)
                        weightedFrames.Add(frame);
                }

                // Mark intermediate skeleton ancestors up to the lowest common ancestor of all weighted bones.
                var skeletonRoot = FindLowestCommonAncestor(weightedFrames);
                foreach (var frame in weightedFrames)
                {
                    var cur = frame;
                    while (cur != null && cur != _imported.RootFrame)
                    {
                        if (!meshPaths.Contains(cur.Path))
                            bonePaths.Add(cur.Path);
                        if (cur == skeletonRoot)
                            break;
                        cur = cur.Parent;
                    }
                }

                // Also mark unweighted non-mesh descendant bones (e.g. end/helper/hair tip bones)
                // inside subtrees that do not contain meshes.
                var hasMeshInSubtree = new HashSet<ImportedFrame>();
                MarkMeshSubtrees(_imported.RootFrame, meshPaths, hasMeshInSubtree);
                foreach (var frame in weightedFrames)
                {
                    MarkDescendantBones(frame, meshPaths, hasMeshInSubtree, bonePaths);
                }
            }

            SetJointsNode(_imported.RootFrame, bonePaths, _exportOptions.castToBone);
        }

        private static ImportedFrame FindLowestCommonAncestor(List<ImportedFrame> frames)
        {
            if (frames.Count == 0) return null;
            var chain = new List<ImportedFrame>();
            for (var f = frames[0]; f != null; f = f.Parent)
                chain.Add(f);
            chain.Reverse();

            int commonLen = chain.Count;
            for (int i = 1; i < frames.Count && commonLen > 0; i++)
            {
                var other = new List<ImportedFrame>();
                for (var f = frames[i]; f != null; f = f.Parent)
                    other.Add(f);
                other.Reverse();

                int limit = Math.Min(commonLen, other.Count);
                int match = 0;
                while (match < limit && chain[match] == other[match])
                    match++;
                commonLen = match;
            }
            return commonLen > 0 ? chain[commonLen - 1] : null;
        }

        private static bool MarkMeshSubtrees(ImportedFrame frame, HashSet<string> meshPaths, HashSet<ImportedFrame> hasMeshInSubtree)
        {
            bool hasMesh = meshPaths.Contains(frame.Path);
            for (int i = 0; i < frame.Count; i++)
            {
                if (MarkMeshSubtrees(frame[i], meshPaths, hasMeshInSubtree))
                    hasMesh = true;
            }
            if (hasMesh)
                hasMeshInSubtree.Add(frame);
            return hasMesh;
        }

        private static void MarkDescendantBones(ImportedFrame parent, HashSet<string> meshPaths, HashSet<ImportedFrame> hasMeshInSubtree, HashSet<string> bonePaths)
        {
            for (int i = 0; i < parent.Count; i++)
            {
                var child = parent[i];
                if (hasMeshInSubtree.Contains(child) || meshPaths.Contains(child.Path))
                    continue;
                bonePaths.Add(child.Path);
                MarkDescendantBones(child, meshPaths, hasMeshInSubtree, bonePaths);
            }
        }

        private void SetJointsNode(ImportedFrame rootFrame, HashSet<string> bonePaths, bool castToBone)
        {
            _context.SetJointsNode(rootFrame, bonePaths, castToBone);
        }

        private void PrepareMaterials()
        {
            _context.PrepareMaterials(_imported.MaterialList.Count, _imported.TextureList.Count);
        }

        private void ExportMeshFrames(ImportedFrame rootFrame, List<ImportedFrame> meshFrames)
        {
            foreach (var meshFrame in meshFrames)
            {
                _context.ExportMeshFromFrame(rootFrame, meshFrame, _imported.MeshList, _imported.MaterialList, _imported.TextureList);
            }
        }

        private HashSet<string> SearchHierarchy()
        {
            if (_imported.MeshList == null || _imported.MeshList.Count == 0)
            {
                return null;
            }

            var exportFrames = new HashSet<string>();

            SearchHierarchy(_imported.RootFrame, _imported.MeshList, exportFrames);

            return exportFrames;
        }

        private static void SearchHierarchy(ImportedFrame rootFrame, List<ImportedMesh> meshList, HashSet<string> exportFrames)
        {
            var frameStack = new Stack<ImportedFrame>();

            frameStack.Push(rootFrame);

            while (frameStack.Count > 0)
            {
                var frame = frameStack.Pop();

                var meshListSome = ImportedHelpers.FindMesh(frame.Path, meshList);

                if (meshListSome != null)
                {
                    var parent = frame;

                    while (parent != null)
                    {
                        exportFrames.Add(parent.Path);
                        parent = parent.Parent;
                    }

                    var boneList = meshListSome.BoneList;

                    if (boneList != null)
                    {
                        foreach (var bone in boneList)
                        {
                            if (!exportFrames.Contains(bone.Path))
                            {
                                var boneParent = rootFrame.FindFrameByPath(bone.Path);

                                while (boneParent != null)
                                {
                                    exportFrames.Add(boneParent.Path);
                                    boneParent = boneParent.Parent;
                                }
                            }
                        }
                    }
                }

                for (var i = frame.Count - 1; i >= 0; i -= 1)
                {
                    frameStack.Push(frame[i]);
                }
            }
        }

    }
}
