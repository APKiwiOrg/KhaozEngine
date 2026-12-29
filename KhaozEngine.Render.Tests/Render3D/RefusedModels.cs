using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>The damaged fixtures of native/tests/fixtures/gltf/refused.txt and what GltfLoader answers to them.</summary>
    internal static class RefusedModels
    {
        internal sealed record Row(string Reason, string Label, string Entry, string Model, string Bytes, string Path,
            string[] Edits)
        {
            public string Name => Label == "-" ? Reason : $"{Reason} {Label}";
        }

        internal const string HostPathIoFailure = "HostPathIoFailure";

        internal static IReadOnlyList<Row> Read(string fixtures) =>
            File.ReadAllLines(System.IO.Path.Combine(fixtures, "refused.txt")).Skip(1)
                .Select(line => line.Split('\t'))
                .Select(fields =>
                {
                    ValidateOutcomes(fields[4], path: false);
                    ValidateOutcomes(fields[5], path: true);
                    return new Row(fields[0], fields[1], fields[2], fields[3], fields[4], fields[5], fields[6..]);
                })
                .ToArray();

        internal static string[] Today(string outcomes) => outcomes.Split("=>", 2)[0].Split('|');

        static void ValidateOutcomes(string column, bool path)
        {
            string[] outcomes = column.Split("=>");
            string[] current = outcomes[0].Split('|');
            static bool Exact(string outcome)
            {
                if (outcome.Contains('|')) return false;
                int details = outcome.IndexOf(' ');
                return details < 0
                    ? outcome is "loads" or "ArgumentException" or "DirectoryNotFoundException"
                        or "FileNotFoundException" or "InvalidOperationException" or "LinkException" or "ModelException"
                        or "NotImplementedException" or "NotSupportedException" or "SchemaException"
                        or "UnauthorizedAccessException"
                    : outcome[..details] is "GltfImportDataException:MalformedModel"
                        or "GltfImportStateException:LimitExceeded" or "GltfImportStateException:NoSkinnedMesh"
                        or "GltfImportStateException:NoTriangles" or "GltfImportStateException:SkinJointIndexOutsideRange"
                        or "GltfImportStateException:SkinJointLimitExceeded" or "GltfImportStateException:ValidationFailed"
                        or "MeshIndexStateException:SourceIndexOutsideVertexCount";
            }
            bool hostIo = path && outcomes.Length == 2 && outcomes[0] == HostPathIoFailure;
            if (outcomes.Length > 2 || current.Length > 2
                || (!hostIo && !current.All(Exact))
                || (outcomes.Length == 2 && !Exact(outcomes[1])))
                throw new InvalidDataException($"Unknown glTF fixture outcome: {column}");
        }

        internal static string FromBytes(string fixtures, Row row)
        {
            byte[] glb = Damaged(fixtures, row);
            return row.Entry switch
            {
                "parts" => Outcome(() => GltfLoader.LoadPartsWithMaterials(glb, "bytes"), "bytes"),
                "skinned" => Outcome(() => GltfLoader.LoadSkinned(glb, "bytes"), "bytes"),
                "clips" => Outcome(() => GltfLoader.LoadAnimations(glb, "bytes"), "bytes"),
                _ => throw new InvalidDataException(row.Entry),
            };
        }

        internal static string FromPath(string fixtures, Row row)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("ke_refused_");
            try
            {
                string path = System.IO.Path.Combine(directory.FullName, "model.glb");
                if (row.Reason is "external_path_rooted" or "external_path_character")
                {
                    row = row with
                    {
                        Edits = row.Edits.Select(edit =>
                            edit.Replace("/a.png", $"/{directory.Name}.png", StringComparison.Ordinal)).ToArray(),
                    };
                }
                File.WriteAllBytes(path, Damaged(fixtures, row));
                bool hostIo = Today(row.Path).Contains(HostPathIoFailure);
                return row.Entry switch
                {
                    "parts" => Outcome(() => GltfLoader.LoadPartsWithMaterials(path), path, hostIo),
                    "skinned" => Outcome(() => GltfLoader.LoadSkinned(path), path, hostIo),
                    "clips" => Outcome(() => GltfLoader.LoadAnimations(path), path, hostIo),
                    _ => throw new InvalidDataException(row.Entry),
                };
            }
            finally { directory.Delete(recursive: true); }
        }

        // The type and every identifier it carries, and no message.
        static string Outcome(Func<object> load, string identity, bool hostIo = false)
        {
            try
            {
                load();
                return "loads";
            }
            catch (Exception error) when (hostIo && error is (IOException or UnauthorizedAccessException))
            {
                return HostPathIoFailure;
            }
            catch (Exception error)
            {
                var text = new StringBuilder(error.GetType().Name);
                void Add(string name, object? value)
                {
                    if (value is not null) text.Append(CultureInfo.InvariantCulture, $" {name}={value}");
                }
                void Named(string? found) =>
                    text.Append(found == identity ? " Identity" : $" Identity={found}");
                switch (error)
                {
                    case GltfImportStateException state:
                        text.Append(':').Append(state.Reason);
                        Named(state.Identity);
                        Add("JointCount", state.JointCount);
                        Add("MaximumJointCount", state.MaximumJointCount);
                        Add("BoneIndices", state.BoneIndices);
                        Add("VertexIndex", state.VertexIndex);
                        Add("PartIndex", state.PartIndex);
                        break;
                    case GltfImportDataException data:
                        text.Append(':').Append(data.Reason);
                        Named(data.Identity);
                        Add("ImageIndex", data.ImageIndex);
                        break;
                    case MeshIndexStateException index:
                        text.Append(':').Append(index.Reason);
                        Named(index.Identity);
                        Add("Index", index.Index);
                        Add("VertexCount", index.VertexCount);
                        break;
                }
                return text.ToString();
            }
        }

        // The same edits as test_render_gltf_refusal_files.cpp makes.
        internal static byte[] Damaged(string fixtures, Row row)
        {
            byte[] file = File.ReadAllBytes(System.IO.Path.Combine(fixtures, row.Model));
            int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
            string json = Encoding.UTF8.GetString(file, 20, jsonLength);
            byte[] binary = file.Length > 28 + jsonLength ? file[(28 + jsonLength)..] : [];
            string[] edits = row.Edits;
            int edit = 0;
            for (; edit < edits.Length && edits[edit] is "json" or "bin"; edit += 3)
            {
                if (edits[edit] == "bin")
                {
                    Convert.FromHexString(edits[edit + 2]).CopyTo(binary.AsSpan(Number(edits[edit + 1])));
                    continue;
                }
                int at = json.IndexOf(edits[edit + 1], StringComparison.Ordinal);
                if (at < 0 || json.IndexOf(edits[edit + 1], at + 1, StringComparison.Ordinal) >= 0)
                    throw new InvalidDataException($"{row.Name}: the part to exchange does not stand in the text once");
                json = json[..at] + Expanded(edits[edit + 2]) + json[(at + edits[edit + 1].Length)..];
            }

            var result = new List<byte>(Glb(json.TrimEnd(' '), binary));
            while (edit < edits.Length)
            {
                switch (edits[edit])
                {
                    case "file":
                        byte[] patch = Convert.FromHexString(edits[edit + 2]);
                        for (int i = 0; i < patch.Length; i++) result[Number(edits[edit + 1]) + i] = patch[i];
                        edit += 3;
                        break;
                    case "cut":
                        int keep = Number(edits[edit + 1]);
                        result.RemoveRange(keep, result.Count - keep);
                        edit += 2;
                        break;
                    case "grow":
                        result.AddRange(Convert.FromHexString(edits[edit + 1]));
                        edit += 2;
                        break;
                    default:
                        throw new InvalidDataException($"{row.Name}: unknown edit {edits[edit]}");
                }
            }
            return result.ToArray();
        }

        static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

        // The upper bound in ~N..M*text~ is exclusive.
        static string Expanded(string text) => Regex.Replace(text, @"~(\d+)\.\.(\d+)\*([^~]*)~", match =>
        {
            var run = new StringBuilder();
            for (int i = Number(match.Groups[1].Value); i < Number(match.Groups[2].Value); i++)
                run.Append(match.Groups[3].Value.Replace("^", i.ToString(CultureInfo.InvariantCulture))
                    .Replace("&", (i + 1).ToString(CultureInfo.InvariantCulture)));
            return run.ToString();
        });

        static byte[] Glb(string json, byte[] binary)
        {
            byte[] text = Encoding.UTF8.GetBytes(json);
            int textLength = (text.Length + 3) / 4 * 4, binaryLength = (binary.Length + 3) / 4 * 4;
            var glb = new byte[20 + textLength + (binaryLength == 0 ? 0 : 8 + binaryLength)];
            var span = glb.AsSpan();
            BinaryPrimitives.WriteUInt32LittleEndian(span, 0x46546C67);
            BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);
            BinaryPrimitives.WriteInt32LittleEndian(span[8..], glb.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span[12..], textLength);
            BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 0x4E4F534A);
            span.Slice(20, textLength).Fill((byte)' ');
            text.CopyTo(span[20..]);
            if (binaryLength != 0)
            {
                BinaryPrimitives.WriteInt32LittleEndian(span[(20 + textLength)..], binaryLength);
                BinaryPrimitives.WriteUInt32LittleEndian(span[(24 + textLength)..], 0x004E4942);
                binary.CopyTo(span[(28 + textLength)..]);
            }
            return glb;
        }
    }
}
