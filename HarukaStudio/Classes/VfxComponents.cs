using System;
using System.Collections.Generic;
using System.IO;

namespace HarukaStudio
{
    public sealed class VfxCurveKey
    {
        public float time;
        public float value;
        public float inSlope;
        public float outSlope;
    }

    public sealed class VfxAnimCurve
    {
        public List<VfxCurveKey> keys = new();
        public int preInfinity;
        public int postInfinity;
        public int rotationOrder;

        public static VfxAnimCurve Read(ObjectReader r)
        {
            var c = new VfxAnimCurve();
            int n = r.ReadInt32();
            if (n < 0 || n > 10000)
                throw new InvalidDataException($"Bad AnimationCurve key count {n} at offset {r.Position - r.byteStart}");
            bool hasWeighted = r.version[0] >= 2018;
            for (int i = 0; i < n; i++)
            {
                var key = new VfxCurveKey
                {
                    time = r.ReadSingle(),
                    value = r.ReadSingle(),
                    inSlope = r.ReadSingle(),
                    outSlope = r.ReadSingle(),
                };
                if (hasWeighted)
                {
                    _ = r.ReadInt32();  // weightedMode
                    _ = r.ReadSingle(); // inWeight
                    _ = r.ReadSingle(); // outWeight
                }
                c.keys.Add(key);
            }
            c.preInfinity = r.ReadInt32();
            c.postInfinity = r.ReadInt32();
            if (r.version[0] > 5 || (r.version[0] == 5 && r.version[1] >= 3))
            {
                c.rotationOrder = r.ReadInt32();
            }
            return c;
        }
    }

    public sealed class VfxMinMaxCurve
    {
        public int state; // 0=Constant, 1=Curve, 2=TwoCurves, 3=TwoConstants
        public float scalar;
        public float minScalar;
        public VfxAnimCurve maxCurve;
        public VfxAnimCurve minCurve;

        public static VfxMinMaxCurve Read(ObjectReader r)
        {
            var m = new VfxMinMaxCurve();
            m.state = r.ReadUInt16();
            r.AlignStream();
            m.scalar = r.ReadSingle();
            if (r.version[0] > 5 || (r.version[0] == 5 && r.version[1] >= 6))
            {
                m.minScalar = r.ReadSingle();
            }
            m.maxCurve = VfxAnimCurve.Read(r);
            m.minCurve = VfxAnimCurve.Read(r);
            return m;
        }
    }

    public sealed class VfxGradient
    {
        public float[][] colors = new float[8][];
        public ushort[] colorTimes = new ushort[8];
        public ushort[] alphaTimes = new ushort[8];
        public int mode;
        public int numColorKeys;
        public int numAlphaKeys;

        public static VfxGradient Read(ObjectReader r)
        {
            var g = new VfxGradient();
            bool floatColors = r.version[0] > 5 || (r.version[0] == 5 && r.version[1] >= 6);
            for (int i = 0; i < 8; i++)
            {
                if (floatColors)
                {
                    g.colors[i] = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
                }
                else
                {
                    uint rgba = r.ReadUInt32();
                    g.colors[i] = new[]
                    {
                        (rgba & 0xFF) / 255f,
                        ((rgba >> 8) & 0xFF) / 255f,
                        ((rgba >> 16) & 0xFF) / 255f,
                        ((rgba >> 24) & 0xFF) / 255f,
                    };
                }
            }
            for (int i = 0; i < 8; i++) g.colorTimes[i] = r.ReadUInt16();
            for (int i = 0; i < 8; i++) g.alphaTimes[i] = r.ReadUInt16();
            if (r.version[0] > 5 || (r.version[0] == 5 && r.version[1] >= 5))
            {
                g.mode = r.ReadInt32();
            }
            g.numColorKeys = r.ReadByte();
            g.numAlphaKeys = r.ReadByte();
            r.AlignStream();
            return g;
        }
    }

    public sealed class VfxMinMaxGradient
    {
        public int state; // 0=Color, 1=Gradient, 2=TwoColors, 3=TwoGradients, 4=RandomColor
        public float[] minColor;
        public float[] maxColor;
        public VfxGradient maxGradient;
        public VfxGradient minGradient;

        public static float[] ReadColor4(ObjectReader r)
            => new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };

        public static VfxMinMaxGradient Read(ObjectReader r)
        {
            var g = new VfxMinMaxGradient();
            g.state = r.ReadUInt16();
            r.AlignStream();
            g.minColor = ReadColor4(r);
            g.maxColor = ReadColor4(r);
            g.maxGradient = VfxGradient.Read(r);
            g.minGradient = VfxGradient.Read(r);
            return g;
        }
    }

    public sealed class VfxBurst
    {
        public float time;
        public VfxMinMaxCurve countCurve;
        public int cycleCount;
        public float repeatInterval;
    }

    public sealed class ParticleSystem : Component
    {
        public float lengthInSec;
        public float simulationSpeed;
        public int stopAction;
        public bool looping, prewarm, playOnAwake, useUnscaledTime, autoRandomSeed, useRigidbodyForVelocity;
        public VfxMinMaxCurve startDelay;
        public int moveWithTransform; // 0=Local, 1=World, 2=Custom
        public PPtr<Transform> moveWithCustomTransform;
        public int scalingMode; // 0=Hierarchy, 1=Local, 2=Shape
        public uint randomSeed;

        // 1. InitialModule
        public bool initialEnabled;
        public VfxMinMaxCurve startLifetime, startSpeed, startSize, startSizeY, startSizeZ;
        public VfxMinMaxCurve startRotationX, startRotationY, startRotation, gravityModifier;
        public VfxMinMaxGradient startColor;
        public float randomizeRotationDirection;
        public int maxNumParticles;
        public bool size3D, rotation3D;

        // 2. ShapeModule
        public bool shapeEnabled;
        public int shapeType;
        public float shapeAngle, shapeLength, shapeBoxX, shapeBoxY, shapeBoxZ;
        public float shapeRadius, shapeRadiusThickness, shapeDonutRadius, shapeArc;
        public float[] shapePos, shapeRot, shapeScale, shapeBoxThickness;
        public PPtr<Mesh> shapeMesh;
        public bool alignToDirection;
        public float randomDirectionAmount, sphericalDirectionAmount, randomPositionAmount;

        // 3. EmissionModule
        public bool emissionEnabled;
        public VfxMinMaxCurve rateOverTime, rateOverDistance;
        public List<VfxBurst> bursts = new();

        // 4. SizeModule
        public bool sizeEnabled, sizeSeparateAxes;
        public VfxMinMaxCurve sizeCurve, sizeY, sizeZ;

        // 5. RotationModule
        public bool rotEnabled, rotSeparateAxes;
        public VfxMinMaxCurve rotX, rotY, rotZ;

        // 6. ColorModule
        public bool colorEnabled;
        public VfxMinMaxGradient colorGradient;

        // 7. UVModule
        public bool uvEnabled;
        public int uvMode, uvTilesX, uvTilesY, uvAnimationType, uvRowIndex, uvRowMode;
        public VfxMinMaxCurve uvFrameOverTime, uvStartFrame;
        public float uvCycles, uvFlipU, uvFlipV;
        public int uvChannelMask;

        // 8. VelocityModule
        public bool velEnabled, velInWorldSpace;
        public VfxMinMaxCurve velX, velY, velZ;
        public VfxMinMaxCurve orbitalX, orbitalY, orbitalZ;
        public VfxMinMaxCurve orbitalOffsetX, orbitalOffsetY, orbitalOffsetZ;
        public VfxMinMaxCurve radial, speedModifier;

        // 9. InheritVelocityModule
        public bool inheritVelEnabled;
        public int inheritVelMode;
        public VfxMinMaxCurve inheritVelCurve;

        // 10. ForceModule
        public bool forceEnabled, forceInWorldSpace, forceRandomizePerFrame;
        public VfxMinMaxCurve forceX, forceY, forceZ;

        // 12. ClampVelocityModule
        public bool clampVelEnabled, clampVelSeparateAxes, clampVelInWorldSpace;
        public VfxMinMaxCurve clampVelX, clampVelY, clampVelZ, clampVelMag, clampVelDrag;
        public float clampVelDampen;

        // 13. NoiseModule
        public bool noiseEnabled, noiseSeparateAxes, noiseDamping;
        public VfxMinMaxCurve noiseStrength, noiseStrengthY, noiseStrengthZ, noiseScrollSpeed;
        public float noiseFrequency;

        public long ParsedBytes;
        public long ExpectedBytes;

        public ParticleSystem(ObjectReader r) : base(r)
        {
            ExpectedBytes = r.byteSize;
            long start = r.byteStart;
            bool isGI = r.Game.Type.IsGI();

            lengthInSec = r.ReadSingle();
            simulationSpeed = r.ReadSingle();
            if (isGI || version[0] > 2017 || (version[0] == 2017 && version[1] >= 2))
            {
                stopAction = r.ReadInt32();
            }
            looping = r.ReadBoolean();
            prewarm = r.ReadBoolean();
            playOnAwake = r.ReadBoolean();
            if (isGI || version[0] > 2017 || (version[0] == 2017 && version[1] >= 1))
            {
                useUnscaledTime = r.ReadBoolean();
            }
            autoRandomSeed = r.ReadBoolean();
            if (isGI || version[0] > 2017 || (version[0] == 2017 && version[1] >= 1))
            {
                useRigidbodyForVelocity = r.ReadBoolean();
            }
            r.AlignStream();
            if (isGI)
            {
                _ = r.ReadInt32(); // GI ringBuffer / extra flags
            }
            startDelay = VfxMinMaxCurve.Read(r);
            moveWithTransform = r.ReadInt32();
            moveWithCustomTransform = new PPtr<Transform>(r);
            scalingMode = r.ReadInt32();
            randomSeed = r.ReadUInt32();
            if (isGI)
            {
                _ = r.ReadInt32();  // GI culling mode
                _ = r.ReadSingle(); // GI culling distance
            }

            // 1. InitialModule
            initialEnabled = r.ReadBoolean(); r.AlignStream();
            startLifetime = VfxMinMaxCurve.Read(r);
            startSpeed = VfxMinMaxCurve.Read(r);
            startColor = VfxMinMaxGradient.Read(r);
            startSize = VfxMinMaxCurve.Read(r);
            startSizeY = VfxMinMaxCurve.Read(r);
            startSizeZ = VfxMinMaxCurve.Read(r);
            startRotationX = VfxMinMaxCurve.Read(r);
            startRotationY = VfxMinMaxCurve.Read(r);
            startRotation = VfxMinMaxCurve.Read(r);
            randomizeRotationDirection = r.ReadSingle();
            maxNumParticles = r.ReadInt32();
            size3D = r.ReadBoolean();
            rotation3D = r.ReadBoolean();
            r.AlignStream();
            gravityModifier = VfxMinMaxCurve.Read(r);

            // 2. ShapeModule
            shapeEnabled = r.ReadBoolean(); r.AlignStream();
            shapeType = r.ReadInt32();
            shapeAngle = r.ReadSingle();
            shapeLength = r.ReadSingle();
            shapeBoxX = r.ReadSingle();
            shapeBoxY = r.ReadSingle();
            shapeBoxZ = r.ReadSingle();
            shapeRadiusThickness = r.ReadSingle();
            shapeDonutRadius = r.ReadSingle();
            shapePos = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
            shapeRot = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
            shapeScale = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
            _ = r.ReadInt32();  // placementMode
            _ = r.ReadInt32();  // m_MeshMaterialIndex
            _ = r.ReadSingle(); // m_MeshNormalOffset
            shapeMesh = new PPtr<Mesh>(r);
            _ = new PPtr<Object>(r); // m_MeshRenderer
            _ = new PPtr<Object>(r); // m_SkinnedMeshRenderer
            _ = r.ReadBoolean(); // m_UseMeshMaterialIndex
            _ = r.ReadBoolean(); // m_UseMeshColors
            alignToDirection = r.ReadBoolean();
            r.AlignStream();
            randomDirectionAmount = r.ReadSingle();
            sphericalDirectionAmount = r.ReadSingle();
            randomPositionAmount = r.ReadSingle();
            // MultiModeParameter radius
            shapeRadius = r.ReadSingle();
            _ = r.ReadInt32();
            _ = r.ReadSingle();
            _ = VfxMinMaxCurve.Read(r);
            // MultiModeParameter arc
            shapeArc = r.ReadSingle();
            _ = r.ReadInt32();
            _ = r.ReadSingle();
            _ = VfxMinMaxCurve.Read(r);
            // GI / Unity 2018+ boxThickness + 3rd MultiModeParameter
            if (isGI || version[0] >= 2018)
            {
                shapeBoxThickness = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
                _ = r.ReadSingle();
                _ = r.ReadInt32();
                _ = r.ReadSingle();
                _ = VfxMinMaxCurve.Read(r);
            }

            // 3. EmissionModule
            emissionEnabled = r.ReadBoolean(); r.AlignStream();
            rateOverTime = VfxMinMaxCurve.Read(r);
            rateOverDistance = VfxMinMaxCurve.Read(r);
            _ = r.ReadInt32(); // m_BurstCount
            int burstVecLen = r.ReadInt32();
            if (burstVecLen < 0 || burstVecLen > 200)
                throw new InvalidDataException($"Bad burstVecLen={burstVecLen} at {r.Position - start}");
            for (int i = 0; i < burstVecLen; i++)
            {
                bursts.Add(new VfxBurst
                {
                    time = r.ReadSingle(),
                    countCurve = VfxMinMaxCurve.Read(r),
                    cycleCount = r.ReadInt32(),
                    repeatInterval = r.ReadSingle(),
                });
            }
            if (isGI)
            {
                // GI Emission LOD block (52 bytes)
                r.ReadBytes(52);
            }

            // 4. SizeModule
            sizeEnabled = r.ReadBoolean(); r.AlignStream();
            sizeCurve = VfxMinMaxCurve.Read(r);
            sizeY = VfxMinMaxCurve.Read(r);
            sizeZ = VfxMinMaxCurve.Read(r);
            sizeSeparateAxes = r.ReadBoolean(); r.AlignStream();

            // 5. RotationModule
            rotEnabled = r.ReadBoolean(); r.AlignStream();
            rotX = VfxMinMaxCurve.Read(r);
            rotY = VfxMinMaxCurve.Read(r);
            rotZ = VfxMinMaxCurve.Read(r);
            rotSeparateAxes = r.ReadBoolean(); r.AlignStream();

            // 6. ColorModule
            colorEnabled = r.ReadBoolean(); r.AlignStream();
            colorGradient = VfxMinMaxGradient.Read(r);

            // 7. UVModule
            uvEnabled = r.ReadBoolean(); r.AlignStream();
            uvMode = r.ReadInt32();
            uvFrameOverTime = VfxMinMaxCurve.Read(r);
            uvStartFrame = VfxMinMaxCurve.Read(r);
            uvTilesX = r.ReadInt32();
            uvTilesY = r.ReadInt32();
            uvAnimationType = r.ReadInt32();
            uvRowIndex = r.ReadInt32();
            uvCycles = r.ReadSingle();
            uvChannelMask = r.ReadInt32();
            uvFlipU = r.ReadSingle();
            uvFlipV = r.ReadSingle();
            uvRowMode = r.ReadInt32();
            int spriteCount = r.ReadInt32();
            if (spriteCount < 0 || spriteCount > 2000)
                throw new InvalidDataException($"Bad spriteCount={spriteCount} at {r.Position - start}");
            for (int i = 0; i < spriteCount; i++) _ = new PPtr<Sprite>(r);

            // 8. VelocityModule
            velEnabled = r.ReadBoolean(); r.AlignStream();
            velX = VfxMinMaxCurve.Read(r);
            velY = VfxMinMaxCurve.Read(r);
            velZ = VfxMinMaxCurve.Read(r);
            orbitalX = VfxMinMaxCurve.Read(r);
            orbitalY = VfxMinMaxCurve.Read(r);
            orbitalZ = VfxMinMaxCurve.Read(r);
            orbitalOffsetX = VfxMinMaxCurve.Read(r);
            orbitalOffsetY = VfxMinMaxCurve.Read(r);
            orbitalOffsetZ = VfxMinMaxCurve.Read(r);
            radial = VfxMinMaxCurve.Read(r);
            speedModifier = VfxMinMaxCurve.Read(r);
            velInWorldSpace = r.ReadBoolean(); r.AlignStream();

            // 9. InheritVelocityModule
            inheritVelEnabled = r.ReadBoolean(); r.AlignStream();
            inheritVelMode = r.ReadInt32();
            inheritVelCurve = VfxMinMaxCurve.Read(r);

            // 10. ForceModule
            forceEnabled = r.ReadBoolean(); r.AlignStream();
            forceX = VfxMinMaxCurve.Read(r);
            forceY = VfxMinMaxCurve.Read(r);
            forceZ = VfxMinMaxCurve.Read(r);
            forceInWorldSpace = r.ReadBoolean();
            forceRandomizePerFrame = r.ReadBoolean();
            r.AlignStream();

            // 11. ExternalForcesModule
            _ = r.ReadBoolean(); r.AlignStream();
            _ = r.ReadSingle();

            // 12. ClampVelocityModule
            clampVelEnabled = r.ReadBoolean(); r.AlignStream();
            clampVelX = VfxMinMaxCurve.Read(r);
            clampVelY = VfxMinMaxCurve.Read(r);
            clampVelZ = VfxMinMaxCurve.Read(r);
            clampVelMag = VfxMinMaxCurve.Read(r);
            clampVelSeparateAxes = r.ReadBoolean();
            clampVelInWorldSpace = r.ReadBoolean();
            _ = r.ReadBoolean();
            _ = r.ReadBoolean();
            clampVelDampen = r.ReadSingle();
            clampVelDrag = VfxMinMaxCurve.Read(r);

            // 13. NoiseModule
            noiseEnabled = r.ReadBoolean(); r.AlignStream();
            noiseStrength = VfxMinMaxCurve.Read(r);
            noiseStrengthY = VfxMinMaxCurve.Read(r);
            noiseStrengthZ = VfxMinMaxCurve.Read(r);
            noiseSeparateAxes = r.ReadBoolean(); r.AlignStream();
            noiseFrequency = r.ReadSingle();
            noiseDamping = r.ReadBoolean(); r.AlignStream();
            _ = r.ReadInt32();  // octaves
            _ = r.ReadSingle(); // octaveMultiplier
            _ = r.ReadSingle(); // octaveScale
            _ = r.ReadInt32();  // quality
            noiseScrollSpeed = VfxMinMaxCurve.Read(r);

            ParsedBytes = r.Position - start;
        }
    }

    public sealed class ParticleSystemRenderer : Renderer
    {
        public ushort renderMode; // 0=Billboard, 1=Stretched, 2=Horizontal, 3=Vertical, 4=Mesh, 5=None
        public byte sortMode;
        public float minParticleSize;
        public float maxParticleSize;
        public float cameraVelocityScale;
        public float velocityScale;
        public float lengthScale;
        public float sortingFudge;
        public float normalDirection;
        public int renderAlignment; // 0=View, 1=World, 2=Local, 3=Facing, 4=Velocity
        public float[] pivot;
        public PPtr<Mesh>[] meshes = new PPtr<Mesh>[4];
        public byte[] vertexStreams = Array.Empty<byte>();
        public long ParsedBytes;
        public long ExpectedBytes;

        public ParticleSystemRenderer(ObjectReader r) : base(r)
        {
            ExpectedBytes = r.byteSize;
            long start = r.byteStart;
            bool isGI = r.Game.Type.IsGI();

            renderMode = r.ReadUInt16();
            sortMode = r.ReadByte();
            r.AlignStream();
            minParticleSize = r.ReadSingle();
            maxParticleSize = r.ReadSingle();
            cameraVelocityScale = r.ReadSingle();
            velocityScale = r.ReadSingle();
            lengthScale = r.ReadSingle();
            sortingFudge = r.ReadSingle();
            normalDirection = r.ReadSingle();
            renderAlignment = r.ReadInt32();
            pivot = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };

            if (isGI)
            {
                // GI cutout / tight mesh polygon block (+48..+156)
                _ = r.ReadInt32();
                _ = r.ReadInt32();
                int polyCount = r.ReadInt32();
                if (polyCount >= 0 && polyCount <= 64)
                    r.ReadBytes(polyCount * 8);
                else
                    throw new InvalidDataException($"Unexpected PSR polyCount={polyCount} at {r.Position - start}");
                r.ReadBytes(32);
            }

            int vsCount = r.ReadInt32();
            if (vsCount < 0 || vsCount > 64)
                throw new InvalidDataException($"Bad PSR vertexStreams count={vsCount}");
            vertexStreams = r.ReadBytes(vsCount);
            r.AlignStream();

            for (int i = 0; i < 4; i++)
                meshes[i] = new PPtr<Mesh>(r);

            if (r.Position - start + 16 <= r.byteSize)
                r.ReadBytes(16);

            ParsedBytes = r.Position - start;
        }
    }

    public sealed class TrailRenderer : Renderer
    {
        public float time;
        public float widthMultiplier;
        public VfxAnimCurve widthCurve;
        public VfxGradient colorGradient;
        public int numCornerVertices;
        public int numCapVertices;
        public int alignment;
        public int textureMode;
        public bool generateLightingData;
        // GI-specific TrailRenderer offset fields right after m_Parameters.generateLightingData
        public bool useOffset;
        public float[] planeNormal;
        public float offsetWidth;
        public float minVertexDistance;
        public bool autodestruct;
        public bool emitting;

        public TrailRenderer(ObjectReader r) : base(r)
        {
            time = r.ReadSingle();
            widthMultiplier = r.ReadSingle();
            widthCurve = VfxAnimCurve.Read(r);
            colorGradient = VfxGradient.Read(r);
            numCornerVertices = r.ReadInt32();
            numCapVertices = r.ReadInt32();
            alignment = r.ReadInt32();
            textureMode = r.ReadInt32();
            generateLightingData = r.ReadBoolean();
            r.AlignStream();

            if (r.Game.Type.IsGI())
            {
                useOffset = r.ReadBoolean();
                r.AlignStream();
                planeNormal = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
                offsetWidth = r.ReadSingle();
            }

            minVertexDistance = r.ReadSingle();
            autodestruct = r.ReadBoolean();
            emitting = r.BytesLeft() > 0 ? r.ReadBoolean() : true;
            r.AlignStream();
        }
    }

    public sealed class LineRenderer : Renderer
    {
        public List<float[]> positions = new();
        public float widthMultiplier;
        public VfxAnimCurve widthCurve;
        public VfxGradient colorGradient;
        public int numCornerVertices;
        public int numCapVertices;
        public int alignment;
        public int textureMode;
        public bool generateLightingData;
        public bool useWorldSpace;
        public bool loop;

        public LineRenderer(ObjectReader r) : base(r)
        {
            int posCount = r.ReadInt32();
            if (posCount < 0 || posCount > 100000)
                throw new InvalidDataException($"Bad LineRenderer position count {posCount}");
            for (int i = 0; i < posCount; i++)
                positions.Add(new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() });

            widthMultiplier = r.ReadSingle();
            widthCurve = VfxAnimCurve.Read(r);
            colorGradient = VfxGradient.Read(r);
            numCornerVertices = r.ReadInt32();
            numCapVertices = r.ReadInt32();
            alignment = r.ReadInt32();
            textureMode = r.ReadInt32();
            generateLightingData = r.ReadBoolean();
            r.AlignStream();
            useWorldSpace = r.ReadBoolean();
            loop = r.BytesLeft() > 0 && r.ReadBoolean();
            r.AlignStream();
        }
    }
}
