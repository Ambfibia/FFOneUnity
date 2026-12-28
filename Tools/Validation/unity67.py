"""Read UnityFS 9 bundles and their external Unity 6000.7 type trees with UnityPy 1.25.4."""
from functools import lru_cache
from pathlib import Path

import UnityPy
from UnityPy.enums import ArchiveFlags
from UnityPy.files.BundleFile import BundleFile, DirectoryInfoFS
from UnityPy.helpers.TypeTreeNode import TypeTreeNode
from UnityPy.streams import EndianBinaryReader


class Archive9(BundleFile):
    def read_fs(self, reader):
        if self.version != 9 or reader.read_long() != reader.Length:
            raise ValueError(f"Unsupported or truncated UnityFS archive {self.name}")
        stored, size = reader.read_u_int(), reader.read_u_int()
        self.dataflags = flags = ArchiveFlags(reader.read_u_int())
        reader.align_stream(16)
        base = reader.Position
        if flags & ArchiveFlags.BlocksInfoAtTheEnd:
            reader.Position = reader.Length - stored
        else:
            base += stored
        if flags & ArchiveFlags.BlockInfoNeedPaddingAtStart:
            base = (base + 15) & ~15
        table = EndianBinaryReader(self.decompress_data(reader.read_bytes(stored), size, flags))
        table.Position = 16
        data = bytearray()
        for index in range(table.read_u_int()):
            length, stored, method = table.read_u_int(), table.read_u_int(), table.read_u_short()
            # v9 stores explicit relative offsets. Padding between compressed
            # blocks is not part of the LZ4 input.
            reader.Position = base + table.read_long()
            block = self.decompress_data(reader.read_bytes(stored), length, method, index)
            if len(block) != length:
                raise ValueError(f"Invalid block length in {self.name}")
            data.extend(block)
        files = [DirectoryInfoFS(table.read_long(), table.read_long(), table.read_u_int(),
                                 table.read_string_to_null()) for _ in range(table.read_u_int())]
        if table.Position != table.Length or any(f.offset < 0 or f.offset + f.size > len(data) for f in files):
            raise ValueError(f"Invalid UnityFS directory in {self.name}")
        return files, EndianBinaryReader(data)

    def read_files(self, reader, files):
        if not self.name.endswith(".typetreedata"):
            return super().read_files(reader, files)
        self.blobs = {}
        for entry in files:
            reader.Position = entry.offset
            self.blobs[entry.path] = reader.read_bytes(entry.size)


@lru_cache(maxsize=1)
def _external_trees(path, modified):
    archive = Archive9(EndianBinaryReader(path.read_bytes()), UnityPy.Environment(), name=path.name)
    nodes = {}

    def resolve(key, stack=()):
        if key in nodes:
            return nodes[key]
        if key in stack:
            raise ValueError(f"Cyclic external type tree {key}")
        reader = EndianBinaryReader(archive.blobs[key], "<")
        root = TypeTreeNode.parse_blob(reader, 33)
        refs = [reader.read_bytes(16).hex() for _ in range(reader.read_u_int())]
        if reader.Position != reader.Length:
            raise ValueError(f"Invalid external type tree {key}")

        def expand(node, level, origin):
            index = origin + node.m_Index
            children = node.m_Children
            if node.m_TypeFlags & 32:
                template = resolve(refs[node.m_RefTypeHash], stack + (key,))
                children = template.m_Children
                origin = index
            return TypeTreeNode(m_Level=level, m_Type=node.m_Type, m_Name=node.m_Name,
                                m_ByteSize=node.m_ByteSize, m_Version=node.m_Version,
                                m_TypeFlags=node.m_TypeFlags & ~32, m_MetaFlag=node.m_MetaFlag,
                                m_Index=index, m_RefTypeHash=0 if node.m_TypeFlags & 32 else node.m_RefTypeHash,
                                m_Children=[expand(child, level + 1, origin)
                                            for child in children])
        nodes[key] = expand(root, 0, 0)
        return nodes[key]

    return resolve


def load(path):
    path = Path(path)
    with path.open("rb") as fp:
        if fp.read(12) != b"UnityFS\0\0\0\0\x09":
            return UnityPy.load(str(path))
    env = UnityPy.Environment()
    archive = Archive9(EndianBinaryReader(path.read_bytes()), env, name=path.name)
    env.files[path.name] = archive
    for file in archive.files.values():
        for entry in getattr(file, "types", []):
            if entry.node is None and entry.type_tree_content_hash:
                companion = path.parent.parent / "AssetBundle.typetreedata"
                tree = _external_trees(companion, companion.stat().st_mtime_ns)
                entry.node = tree(entry.type_tree_content_hash.hex())
    return env
