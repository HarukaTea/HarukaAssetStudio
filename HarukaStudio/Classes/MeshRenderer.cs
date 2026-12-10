using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HarukaStudio
{
    public sealed class MeshRenderer : Renderer
    {
        public PPtr<Mesh> m_AdditionalVertexStreams;
        public MeshRenderer(ObjectReader reader) : base(reader)
        {
            m_AdditionalVertexStreams = new PPtr<Mesh>(reader);
            if (reader.Game.Type == GameType.Planet) _ = new PPtr<Mesh>(reader); // m_EnlightenVertexStream
        }
    }
}
