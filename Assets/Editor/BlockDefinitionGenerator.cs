using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Titania.Editor
{
    public static class BlockDefinitionGenerator
    {
        private const string SourcePath = "Assets/VoxelisX/BlockDefinitions.csv";
        private const string MinecraftSourcePath =
            "Assets/MinecraftSaveLoader/Resources/MinecraftBlockDefinitions.csv";
        private const string HlslPath = "Assets/VoxelisX/VoxelMaterials.hlsl";
        private const string CSharpPath = "Assets/Scripts/Generated/BlockDefinitions.g.cs";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly MaterialDefinition FallbackMaterial = new MaterialDefinition(
            1f, 0f, 1f,
            0f, 0f, 0f,
            0f, 0f, 1f, 1f);
        private static readonly MaterialDefinition AirMaterial = new MaterialDefinition(
            1f, 1f, 1f,
            0f, 0f, 0f,
            0f, 0f, 1f, 1f);

        [MenuItem("Tools/Titania/Generate Block Definitions")]
        public static void Generate()
        {
            try
            {
                List<BlockDefinitionRow> blocks = LoadBlocks(SourcePath);
                List<BlockDefinitionRow> minecraftBlocks = File.Exists(MinecraftSourcePath)
                    ? LoadBlocks(MinecraftSourcePath)
                    : new List<BlockDefinitionRow>();
                ValidateCombinedDefinitions(blocks, minecraftBlocks);

                var materialBlocks = new List<BlockDefinitionRow>(blocks.Count + minecraftBlocks.Count);
                materialBlocks.AddRange(blocks);
                materialBlocks.AddRange(minecraftBlocks);

                string hlsl = UseWindowsLineEndings(GenerateHlsl(materialBlocks));
                string csharp = NormalizeLineEndings(GenerateCSharp(blocks));

                Directory.CreateDirectory(Path.GetDirectoryName(CSharpPath));
                File.WriteAllText(HlslPath, hlsl, Utf8NoBom);
                File.WriteAllText(CSharpPath, csharp, Utf8NoBom);

                AssetDatabase.Refresh();
                string minecraftSource = minecraftBlocks.Count > 0
                    ? $" and {MinecraftSourcePath}"
                    : string.Empty;
                Debug.Log($"Generated {HlslPath} and {CSharpPath} from {SourcePath}{minecraftSource}.");
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("Block Definition Generation Failed", ex.Message, "OK");
            }
        }

        private static string NormalizeLineEndings(string value)
            => value.Replace("\r\n", "\n").Replace('\r', '\n');

        private static string UseWindowsLineEndings(string value)
            => NormalizeLineEndings(value).Replace("\n", "\r\n");

        private static void ValidateCombinedDefinitions(
            IReadOnlyList<BlockDefinitionRow> blocks,
            IReadOnlyList<BlockDefinitionRow> minecraftBlocks)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var ids = new HashSet<ushort>();

            foreach (BlockDefinitionRow block in blocks)
            {
                names.Add(block.Name);
                ids.Add(block.Id);
            }

            foreach (BlockDefinitionRow block in minecraftBlocks)
            {
                if (!names.Add(block.Name))
                {
                    throw new InvalidDataException(
                        $"{MinecraftSourcePath} duplicates generated block name '{block.Name}'.");
                }

                if (!ids.Add(block.Id))
                {
                    throw new InvalidDataException(
                        $"{MinecraftSourcePath} duplicates block id 0x{block.Id:X4}.");
                }
            }
        }

        private static List<BlockDefinitionRow> LoadBlocks(string path)
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Block definition source file not found: {path}");
            }

            string[] lines = File.ReadAllLines(path);
            int headerLineIndex = -1;
            List<string> headers = null;

            for (int i = 0; i < lines.Length; i++)
            {
                if (ShouldSkipLine(lines[i]))
                {
                    continue;
                }

                headerLineIndex = i;
                headers = ParseCsvLine(lines[i]);
                break;
            }

            if (headers == null)
            {
                throw new InvalidDataException($"{path} does not contain a CSV header.");
            }

            Dictionary<string, int> headerMap = BuildHeaderMap(headers);
            RequireHeaders(headerMap,
                "name", "displayName", "id",
                "albedoR", "albedoG", "albedoB",
                "emissionR", "emissionG", "emissionB",
                "smoothness", "metallic", "ior", "extinction");

            var blocks = new List<BlockDefinitionRow>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var ids = new HashSet<ushort>();

            for (int lineIndex = headerLineIndex + 1; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex];
                if (ShouldSkipLine(line))
                {
                    continue;
                }

                List<string> values = ParseCsvLine(line);
                if (values.Count != headers.Count)
                {
                    throw new InvalidDataException(
                        $"{path}:{lineIndex + 1} has {values.Count} columns, expected {headers.Count}.");
                }

                string name = Get(values, headerMap, "name").Trim();
                ValidateName(name, path, lineIndex + 1);

                if (!names.Add(name))
                {
                    throw new InvalidDataException($"{path}:{lineIndex + 1} duplicates block name '{name}'.");
                }

                string displayName = Get(values, headerMap, "displayName").Trim();
                if (string.IsNullOrEmpty(displayName))
                {
                    displayName = ObjectNames.NicifyVariableName(name);
                }

                ushort id = ParseUShort(Get(values, headerMap, "id"), path, lineIndex + 1, "id");
                ValidateId(id, path, lineIndex + 1);

                if (!ids.Add(id))
                {
                    throw new InvalidDataException($"{path}:{lineIndex + 1} duplicates block id 0x{id:X4}.");
                }

                var material = new MaterialDefinition(
                    ParseFloat(Get(values, headerMap, "albedoR"), path, lineIndex + 1, "albedoR", 0.7F),
                    ParseFloat(Get(values, headerMap, "albedoG"), path, lineIndex + 1, "albedoG", 0.4F),
                    ParseFloat(Get(values, headerMap, "albedoB"), path, lineIndex + 1, "albedoB", 0.7F),
                    ParseFloat(Get(values, headerMap, "emissionR"), path, lineIndex + 1, "emissionR", 0.0F),
                    ParseFloat(Get(values, headerMap, "emissionG"), path, lineIndex + 1, "emissionG", 0.0F),
                    ParseFloat(Get(values, headerMap, "emissionB"), path, lineIndex + 1, "emissionB", 0.0F),
                    ParseFloat(Get(values, headerMap, "smoothness"), path, lineIndex + 1, "smoothness", 0.0F),
                    ParseFloat(Get(values, headerMap, "metallic"), path, lineIndex + 1, "metallic", 0.0F),
                    ParseFloat(Get(values, headerMap, "ior"), path, lineIndex + 1, "ior", 1.0F),
                    ParseFloat(Get(values, headerMap, "extinction"), path, lineIndex + 1, "extinction", 0.0F));

                blocks.Add(new BlockDefinitionRow(name, displayName, id, material));
            }

            if (blocks.Count == 0)
            {
                throw new InvalidDataException($"{path} contains no block rows.");
            }

            return blocks;
        }

        private static string GenerateHlsl(IReadOnlyList<BlockDefinitionRow> blocks)
        {
            MaterialDefinition[] opaque = BuildOpaqueTable(blocks);
            MaterialDefinition[] transparent = BuildTransparentTable(blocks);
            var builder = new StringBuilder();

            builder.AppendLine("// <auto-generated>");
            builder.AppendLine(
                $"// Generated by Titania.BlockDefinitionGenerator from {SourcePath} and {MinecraftSourcePath}.");
            builder.AppendLine("// </auto-generated>");
            builder.AppendLine();
            builder.AppendLine("#include \"Packages/com.voxelis.voxelisx/Runtime/Rendering/Shaders/def/VoxelisXUtils.hlsl\"");
            builder.AppendLine();
            builder.AppendLine("#define GET_MATERIAL GetMaterial");
            builder.AppendLine();
            builder.AppendLine("struct VoxelMaterial");
            builder.AppendLine("{");
            builder.AppendLine("    float3 albedo;");
            builder.AppendLine("    float3 emission;");
            builder.AppendLine();
            builder.AppendLine("    float smoothness;");
            builder.AppendLine("    float metallic;");
            builder.AppendLine();
            builder.AppendLine("    // Transparency");
            builder.AppendLine("    float IOR;");
            builder.AppendLine("    float extinction;");
            builder.AppendLine("};");
            builder.AppendLine();
            builder.AppendLine($"static VoxelMaterial fallback = {FormatHlslMaterial(FallbackMaterial)};");
            builder.AppendLine();
            AppendHlslTable(builder, "MatTableOpaque", opaque);
            builder.AppendLine();
            AppendHlslTable(builder, "MatTableTransparent", transparent);
            builder.AppendLine();
            builder.AppendLine($"static uint MatNumOpaque = {opaque.Length};");
            builder.AppendLine($"static uint MatNumTransparent = {transparent.Length};");
            builder.AppendLine();
            builder.AppendLine("static VoxelMaterial GetMaterial(int ID)");
            builder.AppendLine("{");
            builder.AppendLine("    const bool isOpaque = IsOpaque(ID);");
            builder.AppendLine();
            builder.AppendLine("    if(isOpaque)");
            builder.AppendLine("    {");
            builder.AppendLine("        int OpaqueID = ID - 0x8000;");
            builder.AppendLine("        if(OpaqueID < 0 || OpaqueID >= MatNumOpaque){ return fallback; }");
            builder.AppendLine("        return MatTableOpaque[OpaqueID];");
            builder.AppendLine("    }");
            builder.AppendLine("    else");
            builder.AppendLine("    {");
            builder.AppendLine("        int TransparentID = ID & 0x01FF;");
            builder.AppendLine("        if(TransparentID >= MatNumTransparent){ return fallback; }");
            builder.AppendLine("        return MatTableTransparent[TransparentID];");
            builder.AppendLine("    }");
            builder.AppendLine("}");
            builder.AppendLine();
            builder.AppendLine("// Pure color voxels");
            builder.AppendLine("static VoxelMaterial GetMaterial_Color(int ID)");
            builder.AppendLine("{");
            builder.AppendLine("    VoxelMaterial mat;");
            builder.AppendLine();
            builder.AppendLine("    float3 color = float3(((ID >> 11) & 0x1F) / 31.0, ((ID >> 6) & 0x1F) / 31.0, ((ID >> 1) & 0x1F) / 31.0);");
            builder.AppendLine("    mat.albedo = color * (1 - (ID & 0x1));");
            builder.AppendLine("    mat.emission = color * (ID & 0x1) * 1.0;");
            builder.AppendLine();
            builder.AppendLine("    mat.smoothness = 0.0;");
            builder.AppendLine("    mat.metallic = 0.0;");
            builder.AppendLine("    mat.IOR = 1;");
            builder.AppendLine("    mat.extinction = 0;");
            builder.AppendLine();
            builder.AppendLine("    return mat;");
            builder.AppendLine("}");

            return builder.ToString();
        }

        private static string GenerateCSharp(IReadOnlyList<BlockDefinitionRow> blocks)
        {
            var builder = new StringBuilder();
            builder.AppendLine("// <auto-generated>");
            builder.AppendLine($"// Generated by Titania.BlockDefinitionGenerator from {SourcePath}.");
            builder.AppendLine("// </auto-generated>");
            builder.AppendLine();
            builder.AppendLine("using System.Collections.Generic;");
            builder.AppendLine("using UnityEngine;");
            builder.AppendLine("using Voxelis;");
            builder.AppendLine();
            builder.AppendLine("namespace Titania");
            builder.AppendLine("{");
            builder.AppendLine("    public readonly struct BlockAppearance");
            builder.AppendLine("    {");
            builder.AppendLine("        public readonly Color Albedo;");
            builder.AppendLine("        public readonly Color Emission;");
            builder.AppendLine("        public readonly float Smoothness;");
            builder.AppendLine("        public readonly float Metallic;");
            builder.AppendLine("        public readonly float Ior;");
            builder.AppendLine("        public readonly float Extinction;");
            builder.AppendLine();
            builder.AppendLine("        public BlockAppearance(");
            builder.AppendLine("            Color albedo,");
            builder.AppendLine("            Color emission,");
            builder.AppendLine("            float smoothness,");
            builder.AppendLine("            float metallic,");
            builder.AppendLine("            float ior,");
            builder.AppendLine("            float extinction)");
            builder.AppendLine("        {");
            builder.AppendLine("            Albedo = albedo;");
            builder.AppendLine("            Emission = emission;");
            builder.AppendLine("            Smoothness = smoothness;");
            builder.AppendLine("            Metallic = metallic;");
            builder.AppendLine("            Ior = ior;");
            builder.AppendLine("            Extinction = extinction;");
            builder.AppendLine("        }");
            builder.AppendLine("    }");
            builder.AppendLine();
            builder.AppendLine("    public readonly struct BlockDefinition");
            builder.AppendLine("    {");
            builder.AppendLine("        public readonly string Name;");
            builder.AppendLine("        public readonly string DisplayName;");
            builder.AppendLine("        public readonly ushort Id;");
            builder.AppendLine("        public readonly Block Block;");
            builder.AppendLine("        public readonly BlockAppearance Appearance;");
            builder.AppendLine();
            builder.AppendLine("        public BlockDefinition(");
            builder.AppendLine("            string name,");
            builder.AppendLine("            string displayName,");
            builder.AppendLine("            ushort id,");
            builder.AppendLine("            BlockAppearance appearance)");
            builder.AppendLine("        {");
            builder.AppendLine("            Name = name;");
            builder.AppendLine("            DisplayName = displayName;");
            builder.AppendLine("            Id = id;");
            builder.AppendLine("            Block = new Block(id);");
            builder.AppendLine("            Appearance = appearance;");
            builder.AppendLine("        }");
            builder.AppendLine("    }");
            builder.AppendLine();
            builder.AppendLine("    public static class Blocks");
            builder.AppendLine("    {");
            foreach (BlockDefinitionRow block in blocks)
            {
                builder.AppendLine($"        public static readonly Block {block.Name} = new Block({block.Id});");
            }
            builder.AppendLine("    }");
            builder.AppendLine();
            builder.AppendLine("    public static class BlockDefinitions");
            builder.AppendLine("    {");
            for (int i = 0; i < blocks.Count; i++)
            {
                BlockDefinitionRow block = blocks[i];
                builder.AppendLine($"        public static readonly BlockDefinition {block.Name} = new BlockDefinition(");
                builder.AppendLine($"            \"{EscapeCSharpString(block.Name)}\",");
                builder.AppendLine($"            \"{EscapeCSharpString(block.DisplayName)}\",");
                builder.AppendLine($"            0x{block.Id:X4},");
                builder.AppendLine("            new BlockAppearance(");
                builder.AppendLine($"                new Color({FormatCSharpFloat(block.Material.AlbedoR)}, {FormatCSharpFloat(block.Material.AlbedoG)}, {FormatCSharpFloat(block.Material.AlbedoB)}, 1f),");
                builder.AppendLine($"                new Color({FormatCSharpFloat(block.Material.EmissionR)}, {FormatCSharpFloat(block.Material.EmissionG)}, {FormatCSharpFloat(block.Material.EmissionB)}, 1f),");
                builder.AppendLine($"                {FormatCSharpFloat(block.Material.Smoothness)},");
                builder.AppendLine($"                {FormatCSharpFloat(block.Material.Metallic)},");
                builder.AppendLine($"                {FormatCSharpFloat(block.Material.Ior)},");
                builder.AppendLine($"                {FormatCSharpFloat(block.Material.Extinction)}));");
                if (i < blocks.Count - 1)
                {
                    builder.AppendLine();
                }
            }
            builder.AppendLine();
            builder.AppendLine("        public static readonly BlockDefinition[] All =");
            builder.AppendLine("        {");
            foreach (BlockDefinitionRow block in blocks)
            {
                builder.AppendLine($"            {block.Name},");
            }
            builder.AppendLine("        };");
            builder.AppendLine();
            builder.AppendLine("        private static readonly Dictionary<ushort, BlockDefinition> ById = new Dictionary<ushort, BlockDefinition>");
            builder.AppendLine("        {");
            foreach (BlockDefinitionRow block in blocks)
            {
                builder.AppendLine($"            {{ {block.Name}.Id, {block.Name} }},");
            }
            builder.AppendLine("        };");
            builder.AppendLine();
            builder.AppendLine("        public static bool TryGet(Block block, out BlockDefinition definition)");
            builder.AppendLine("            => ById.TryGetValue(block.id, out definition);");
            builder.AppendLine();
            builder.AppendLine("        public static bool TryGet(ushort id, out BlockDefinition definition)");
            builder.AppendLine("            => ById.TryGetValue(id, out definition);");
            builder.AppendLine();
            builder.AppendLine("        public static BlockDefinition Get(Block block)");
            builder.AppendLine("        {");
            builder.AppendLine("            if (TryGet(block, out BlockDefinition definition))");
            builder.AppendLine("            {");
            builder.AppendLine("                return definition;");
            builder.AppendLine("            }");
            builder.AppendLine();
            builder.AppendLine("            throw new KeyNotFoundException($\"No generated block definition exists for id 0x{block.id:X4}.\");");
            builder.AppendLine("        }");
            builder.AppendLine("    }");
            builder.AppendLine("}");
            return builder.ToString();
        }

        private static MaterialDefinition[] BuildOpaqueTable(IReadOnlyList<BlockDefinitionRow> blocks)
        {
            int maxIndex = -1;
            foreach (BlockDefinitionRow block in blocks)
            {
                if (block.IsOpaque)
                {
                    maxIndex = Math.Max(maxIndex, block.OpaqueIndex);
                }
            }

            var table = new MaterialDefinition[Math.Max(1, maxIndex + 1)];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = FallbackMaterial;
            }

            foreach (BlockDefinitionRow block in blocks)
            {
                if (block.IsOpaque)
                {
                    table[block.OpaqueIndex] = block.Material;
                }
            }

            return table;
        }

        private static MaterialDefinition[] BuildTransparentTable(IReadOnlyList<BlockDefinitionRow> blocks)
        {
            int maxIndex = 0;
            foreach (BlockDefinitionRow block in blocks)
            {
                if (!block.IsOpaque)
                {
                    maxIndex = Math.Max(maxIndex, block.TransparentIndex);
                }
            }

            var table = new MaterialDefinition[Math.Max(1, maxIndex + 1)];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = FallbackMaterial;
            }

            table[0] = AirMaterial;
            foreach (BlockDefinitionRow block in blocks)
            {
                if (!block.IsOpaque)
                {
                    table[block.TransparentIndex] = block.Material;
                }
            }

            return table;
        }

        private static void AppendHlslTable(StringBuilder builder, string tableName, IReadOnlyList<MaterialDefinition> table)
        {
            builder.AppendLine($"static VoxelMaterial {tableName}[{table.Count}] =");
            builder.AppendLine("{");
            for (int i = 0; i < table.Count; i++)
            {
                string suffix = i == table.Count - 1 ? string.Empty : ",";
                builder.AppendLine($"    {FormatHlslMaterial(table[i])}{suffix}");
            }
            builder.AppendLine("};");
        }

        private static string FormatHlslMaterial(MaterialDefinition material)
            => $"{{{{{FormatHlslFloat(material.AlbedoR)}, {FormatHlslFloat(material.AlbedoG)}, {FormatHlslFloat(material.AlbedoB)}}}, " +
               $"{{{FormatHlslFloat(material.EmissionR)}, {FormatHlslFloat(material.EmissionG)}, {FormatHlslFloat(material.EmissionB)}}}, " +
               $"{FormatHlslFloat(material.Smoothness)}, {FormatHlslFloat(material.Metallic)}, " +
               $"{FormatHlslFloat(material.Ior)}, {FormatHlslFloat(material.Extinction)}}}";

        private static Dictionary<string, int> BuildHeaderMap(IReadOnlyList<string> headers)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Count; i++)
            {
                string header = headers[i].Trim();
                if (string.IsNullOrEmpty(header))
                {
                    throw new InvalidDataException($"CSV header column {i + 1} is empty.");
                }

                if (map.ContainsKey(header))
                {
                    throw new InvalidDataException($"CSV header duplicates column '{header}'.");
                }

                map.Add(header, i);
            }

            return map;
        }

        private static void RequireHeaders(Dictionary<string, int> headerMap, params string[] headers)
        {
            foreach (string header in headers)
            {
                if (!headerMap.ContainsKey(header))
                {
                    throw new InvalidDataException($"CSV header is missing required column '{header}'.");
                }
            }
        }

        private static string Get(IReadOnlyList<string> values, Dictionary<string, int> headerMap, string header)
            => values[headerMap[header]];

        private static bool ShouldSkipLine(string line)
        {
            string trimmed = line.Trim();
            return trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal);
        }

        private static List<string> ParseCsvLine(string line)
        {
            var values = new List<string>();
            var value = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        value.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (c == ',' && !inQuotes)
                {
                    values.Add(value.ToString());
                    value.Clear();
                }
                else
                {
                    value.Append(c);
                }
            }

            if (inQuotes)
            {
                throw new InvalidDataException($"CSV line has an unclosed quote: {line}");
            }

            values.Add(value.ToString());
            return values;
        }

        private static ushort ParseUShort(string raw, string path, int line, string column)
        {
            string value = raw.Trim();
            NumberStyles style = NumberStyles.Integer;
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                value = value.Substring(2);
                style = NumberStyles.HexNumber;
            }

            if (!uint.TryParse(value, style, CultureInfo.InvariantCulture, out uint parsed) || parsed > ushort.MaxValue)
            {
                throw new InvalidDataException($"{path}:{line} has invalid {column} value '{raw}'.");
            }

            return (ushort)parsed;
        }

        private static float ParseFloat(string raw, string path, int line, string column, float defaultValue = 0.0f)
        {
            if (raw.Trim().Length == 0)
            {
                return defaultValue;
            }
            
            if (!float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                throw new InvalidDataException($"{path}:{line} has invalid {column} value '{raw}'.");
            }

            return parsed;
        }

        private static void ValidateId(ushort id, string path, int line)
        {
            if (id == 0)
            {
                throw new InvalidDataException($"{path}:{line} uses reserved air id 0x0000.");
            }

            bool isOpaque = (id & 0x8000) != 0;
            if (!isOpaque && (id & ~0x01FF) != 0)
            {
                throw new InvalidDataException(
                    $"{path}:{line} uses transparent id 0x{id:X4}; transparent block definitions must use 0x0001 through 0x01FF.");
            }
        }

        private static void ValidateName(string name, string path, int line)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidDataException($"{path}:{line} has an empty block name.");
            }

            if (!IsIdentifierStart(name[0]))
            {
                throw new InvalidDataException($"{path}:{line} block name '{name}' is not a valid C# identifier.");
            }

            for (int i = 1; i < name.Length; i++)
            {
                if (!IsIdentifierPart(name[i]))
                {
                    throw new InvalidDataException($"{path}:{line} block name '{name}' is not a valid C# identifier.");
                }
            }

            if (CSharpKeywords.Contains(name))
            {
                throw new InvalidDataException($"{path}:{line} block name '{name}' is a reserved C# keyword.");
            }
        }

        private static bool IsIdentifierStart(char c)
            => c == '_' || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        private static bool IsIdentifierPart(char c)
            => IsIdentifierStart(c) || (c >= '0' && c <= '9');

        private static string EscapeCSharpString(string value)
            => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static string FormatHlslFloat(float value)
            => value.ToString("0.########", CultureInfo.InvariantCulture);

        private static string FormatCSharpFloat(float value)
            => value.ToString("0.########", CultureInfo.InvariantCulture) + "f";

        private static readonly HashSet<string> CSharpKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch",
            "char", "checked", "class", "const", "continue", "decimal", "default",
            "delegate", "do", "double", "else", "enum", "event", "explicit",
            "extern", "false", "finally", "fixed", "float", "for", "foreach",
            "goto", "if", "implicit", "in", "int", "interface", "internal", "is",
            "lock", "long", "namespace", "new", "null", "object", "operator",
            "out", "override", "params", "private", "protected", "public",
            "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
            "stackalloc", "static", "string", "struct", "switch", "this", "throw",
            "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe",
            "ushort", "using", "virtual", "void", "volatile", "while"
        };

        private readonly struct BlockDefinitionRow
        {
            public readonly string Name;
            public readonly string DisplayName;
            public readonly ushort Id;
            public readonly MaterialDefinition Material;

            public BlockDefinitionRow(
                string name,
                string displayName,
                ushort id,
                MaterialDefinition material)
            {
                Name = name;
                DisplayName = displayName;
                Id = id;
                Material = material;
            }

            public bool IsOpaque => (Id & 0x8000) != 0;
            public int OpaqueIndex => Id - 0x8000;
            public int TransparentIndex => Id & 0x01FF;
        }

        private readonly struct MaterialDefinition
        {
            public readonly float AlbedoR;
            public readonly float AlbedoG;
            public readonly float AlbedoB;
            public readonly float EmissionR;
            public readonly float EmissionG;
            public readonly float EmissionB;
            public readonly float Smoothness;
            public readonly float Metallic;
            public readonly float Ior;
            public readonly float Extinction;

            public MaterialDefinition(
                float albedoR,
                float albedoG,
                float albedoB,
                float emissionR,
                float emissionG,
                float emissionB,
                float smoothness,
                float metallic,
                float ior,
                float extinction)
            {
                AlbedoR = albedoR;
                AlbedoG = albedoG;
                AlbedoB = albedoB;
                EmissionR = emissionR;
                EmissionG = emissionG;
                EmissionB = emissionB;
                Smoothness = smoothness;
                Metallic = metallic;
                Ior = ior;
                Extinction = extinction;
            }
        }
    }
}
