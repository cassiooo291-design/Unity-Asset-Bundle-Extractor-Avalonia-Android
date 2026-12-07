using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace UABEAndroid
{
    public record DeepCopyResult(AssetItem Root, int Components, bool Registered, bool MeshCopied, string? Warning);

    // Tabelas, "Onde é usado?" e duplicação com componentes.
    public sealed partial class AssetSession
    {
        // ---------- tabelas ----------

        public TableModel? LoadTable(AssetItem item)
        {
            if (item.TypeName != "TextAsset")
                throw new NotSupportedException("Só os TextAsset podem ser abertos como tabela.");
            return TableModel.TryLoad(GetText(item));
        }

        public void SaveTable(AssetItem item, TableModel table)
        {
            byte[] bytes = table.Save();
            AssetTypeValueField fields = ReadFields(item);
            fields["m_Script"].AsByteArray = bytes;
            Apply(item, fields.WriteToByteArray());
        }

        // Grava bytes em bruto no conteúdo de um TextAsset (editor binário).
        public void SaveBytes(AssetItem item, byte[] bytes)
        {
            if (item.TypeName != "TextAsset")
                throw new NotSupportedException("Só os TextAsset têm este tipo de conteúdo.");
            AssetTypeValueField fields = ReadFields(item);
            fields["m_Script"].AsByteArray = bytes;
            Apply(item, fields.WriteToByteArray());
        }

        // Todos os TextAsset abertos (as tabelas do jogo), por ordem de nome.
        public List<AssetItem> ListTextAssets()
        {
            List<AssetItem> result = new List<AssetItem>();
            foreach (OpenAssetsFile file in AllAssetsFiles())
            {
                if (NeedsUnityVersion(file))
                    continue;
                result.AddRange(ListAssets(file, null).Where(i => i.TypeName == "TextAsset"));
            }
            return result.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ---------- onde é usado ----------

        // Procura os assets do mesmo ficheiro que apontam (PPtr) para o asset indicado.
        public List<AssetItem> FindReferences(AssetItem target, out int skipped)
        {
            skipped = 0;
            long id = target.Container.PathId;
            byte[] pattern = BitConverter.GetBytes(id);
            List<AssetItem> found = new List<AssetItem>();

            foreach (AssetItem item in ListAssets(target.File, null))
            {
                if (item.Container.PathId == id)
                    continue;
                if (item.Container.Size > 96u * 1024 * 1024)
                {
                    skipped++;
                    continue;
                }
                if (ContainsPointer(GetRawData(item), pattern))
                    found.Add(item);
            }
            return found;
        }

        // um PPtr são 4 bytes de ficheiro (0 = o mesmo) e 8 bytes de Path ID, alinhados a 4
        internal static bool ContainsPointer(byte[] data, byte[] pattern)
        {
            ReadOnlySpan<byte> span = data;
            int at = 0;
            while (at + 8 <= data.Length)
            {
                int index = span.Slice(at).IndexOf(pattern);
                if (index < 0)
                    return false;
                int position = at + index;
                if (position >= 4 && position % 4 == 0 && BitConverter.ToInt32(data, position - 4) == 0)
                    return true;
                at = position + 1;
            }
            return false;
        }

        // ---------- duplicar com componentes ----------

        // Copia um GameObject com o Transform, o SkinnedMeshRenderer, os scripts, etc.
        // As cópias apontam para o novo GameObject; materiais e texturas continuam partilhados.
        // Com copyMesh, a malha também é copiada (com o mesmo nome), para se poder trocar sem afetar o original.
        public DeepCopyResult DuplicateWithComponents(AssetItem go, string newName, bool copyMesh)
        {
            if (go.TypeName != "GameObject")
                throw new NotSupportedException("Escolhe um GameObject.");
            OpenAssetsFile file = go.File;
            if (file.Instance.file.Header.Version <= 0x10 || go.Container.FileReader!.BigEndian)
                throw new NotSupportedException("Este formato de ficheiro antigo não é suportado.");

            byte[] data = GetRawData(go);
            int count = data.Length >= 4 ? BitConverter.ToInt32(data, 0) : -1;
            int nameStart = 4 + count * 12 + 4;
            if (count < 0 || count > 4096 || nameStart + 4 > data.Length)
                throw new InvalidDataException("Este GameObject está num formato inesperado.");
            int nameLength = BitConverter.ToInt32(data, nameStart);
            int nameEnd = nameStart + 4 + ((nameLength + 3) & ~3);
            if (nameLength < 0 || nameEnd > data.Length)
                throw new InvalidDataException("Este GameObject está num formato inesperado.");

            Dictionary<long, AssetItem> byId = ListAssets(file, null).ToDictionary(i => i.Container.PathId);
            bool wasDirty = file.Dirty, hadChanges = HasUnsavedChanges;
            List<long> createdIds = new List<long>();
            Dictionary<long, long> map = new Dictionary<long, long>();

            long rootId = NextPathId(file);
            AddRaw(file, rootId, go.Container.ClassId, go.Container.MonoId, data, createdIds);
            map[go.Container.PathId] = rootId;

            try
            {
                byte[] root = (byte[])data.Clone();
                int copied = 0;
                bool meshCopied = false;
                string? warning = null;

                for (int i = 0; i < count; i++)
                {
                    int at = 4 + i * 12;
                    if (BitConverter.ToInt32(data, at) != 0)
                        continue; // componente noutro ficheiro: fica partilhado
                    long oldId = BitConverter.ToInt64(data, at + 4);
                    if (!byId.TryGetValue(oldId, out AssetItem? component))
                        continue;

                    byte[] part = GetRawData(component);
                    // o primeiro PPtr de qualquer componente é o GameObject a que pertence
                    if (part.Length >= 12 && BitConverter.ToInt32(part, 0) == 0 &&
                        BitConverter.ToInt64(part, 4) == go.Container.PathId)
                        BitConverter.GetBytes(rootId).CopyTo(part, 4);

                    long newId = NextPathId(file);
                    AddRaw(file, newId, component.Container.ClassId, component.Container.MonoId, part, createdIds);
                    map[oldId] = newId;
                    BitConverter.GetBytes(newId).CopyTo(root, at + 4);
                    copied++;

                    if (component.TypeName == "Transform")
                        warning ??= CheckTransform(file, newId);

                    if (copyMesh && component.TypeName is "SkinnedMeshRenderer" or "MeshFilter")
                        meshCopied |= CopyMeshOf(file, newId, byId, newName, createdIds, map);
                }

                // nome novo
                byte[] text = Encoding.UTF8.GetBytes(newName);
                using MemoryStream output = new MemoryStream();
                output.Write(root, 0, nameStart);
                output.Write(BitConverter.GetBytes(text.Length));
                output.Write(text);
                output.Write(new byte[(4 - text.Length % 4) % 4]);
                output.Write(root, nameEnd, root.Length - nameEnd);
                file.Changes[rootId] = output.ToArray();

                file.Dirty = true;
                Changed();
                AssetItem rootItem = CreateAddedItem(file, rootId);
                bool registered = Register(file, go.Container.PathId, rootId, go.Name, newName, map);
                return new DeepCopyResult(rootItem, copied, registered, meshCopied, warning);
            }
            catch
            {
                foreach (long id in createdIds)
                {
                    file.Added.Remove(id);
                    file.Changes.Remove(id);
                }
                file.Dirty = wasDirty;
                HasUnsavedChanges = hadChanges;
                Revision++;
                throw;
            }
        }

        // A cópia de um Transform com pai ou filhos continua a apontar para eles, que não a conhecem.
        private string? CheckTransform(OpenAssetsFile file, long id)
        {
            try
            {
                AssetTypeValueField fields = ReadFields(CreateAddedItem(file, id));
                bool children = fields["m_Children.Array"].Children.Count > 0;
                bool father = fields["m_Father.m_PathID"].AsLong != 0;
                if (children || father)
                    return "O Transform original tem " + (father ? "um pai" : "") + (father && children ? " e " : "") +
                           (children ? "filhos" : "") + ": a cópia partilha-os, mas eles não a listam.";
            }
            catch
            {
                // sem aviso se não for possível ler
            }
            return null;
        }

        private static void AddRaw(OpenAssetsFile file, long id, int classId, ushort monoId, byte[] data, List<long> created)
        {
            file.Added[id] = new AddedAsset(classId, monoId);
            file.Changes[id] = data;
            created.Add(id);
        }

        // Dá ao renderizador copiado uma cópia própria da malha. Devolve false se não houver malha para copiar.
        private bool CopyMeshOf(OpenAssetsFile file, long rendererId, Dictionary<long, AssetItem> byId, string meshName,
                                List<long> created, Dictionary<long, long> map)
        {
            AssetItem renderer = CreateAddedItem(file, rendererId);
            AssetTypeValueField fields = ReadFields(renderer);
            AssetTypeValueField pointer = fields["m_Mesh"];
            if (pointer.IsDummy || pointer["m_FileID"].AsInt != 0)
                return false;

            long meshId = pointer["m_PathID"].AsLong;
            if (!byId.TryGetValue(meshId, out AssetItem? mesh) || mesh.TypeName != "Mesh")
                return false;

            long newId = NextPathId(file);
            AddRaw(file, newId, mesh.Container.ClassId, mesh.Container.MonoId, Rename(mesh, meshName), created);
            map[meshId] = newId;

            pointer["m_PathID"].AsLong = newId;
            file.Changes[rendererId] = fields.WriteToByteArray();
            return true;
        }
    }
}
