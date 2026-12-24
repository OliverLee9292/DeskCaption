"""Every file that setup downloads, pinned by address, size and SHA-256. A new version of anything is a change here, tested;
it is never looked up on the administrator's PC."""

from dataclasses import dataclass, field
from pathlib import Path

from .messages import tr

LLAMA_BUILD = "b13368"


@dataclass(frozen=True)
class File:
    name: str
    size: int
    sha256: str
    urls: tuple[str, ...]  # tried in this order; the hash makes a mirror as good as the original


@dataclass(frozen=True)
class Package:
    id: str
    title: str
    license: str
    folder: str  # below the root folder of the installation
    files: tuple[File, ...]
    unpack: tuple[str, ...] = field(default=())  # for archives: the files we need out of them
    unpacked: int = 0  # bytes

    @property
    def size(self) -> int:
        return sum(f.size for f in self.files)

    @property
    def path(self) -> str:
        """What goes into the settings: the folder, or the file for a model that is a single file, or the program."""
        if self.unpack:
            return f"{self.folder}/llama-server.exe"
        return self.folder if len(self.files) > 1 else f"{self.folder}/{self.files[0].name}"


def _hugging_face(repository: str, commit: str, name: str, size: int, sha256: str, *mirrors: str) -> File:
    return File(
        name,
        size,
        sha256,
        (
            f"https://huggingface.co/{repository}/resolve/{commit}/{name}",
            *(f"https://{host}/models/{path}/resolve/master/{name}" for host, path in (m.split("/", 1) for m in mirrors)),
        ),
    )


def _llama(variant: str, title: str, unpacked: int, *archives: tuple[str, int, str]) -> Package:
    base = f"https://github.com/ggml-org/llama.cpp/releases/download/{LLAMA_BUILD}/"
    files = tuple(File(name, size, sha256, (base + name,)) for name, size, sha256 in archives)
    terms = "MIT; NVIDIA's files: CUDA EULA" if "cuda" in variant else "MIT"
    return Package(
        f"llama-{variant}", f"llama.cpp for {title}", terms, f"runtime/llama-{LLAMA_BUILD}-{variant}", files, _LLAMA_FILES, unpacked
    )


# only what the server needs: virus scanners often object to the other programs in the archives
_LLAMA_FILES = (
    "llama-server.exe",
    "llama-server-impl.dll",
    "llama-common.dll",
    "llama.dll",
    "mtmd.dll",
    "ggml.dll",
    "ggml-base.dll",
    "ggml-cpu*.dll",
    "ggml-vulkan.dll",
    "ggml-cuda.dll",
    "libomp.dll",
    "LICENSE*",
    "cudart64_*.dll",
    "cublas64_*.dll",
    "cublasLt64_*.dll",
)
_TURBO = ("dropbox-dash/faster-whisper-large-v3-turbo", "0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf")
_SMALL = ("Systran/faster-whisper-small", "536b0662742c02347bc0e980a01041f333bce120")

PACKAGES = {
    package.id: package
    for package in (
        Package(
            "turbo",
            "Whisper large-v3-turbo (speech)",
            "MIT",
            "models/whisper-large-v3-turbo",
            (
                _hugging_face(*_TURBO, "model.bin", 1617884929, "e76620f83d5f5b69efd3d87e3dc180c1bd21df9fbebacfd4335e5e1efcc018da"),
                _hugging_face(*_TURBO, "config.json", 2263, "b0253ea6c0d3bea6b1e19e91a02acfd3b53f4467362efcb5a3e6b16c9b3a9b7e"),
                _hugging_face(*_TURBO, "preprocessor_config.json", 340, "7ccc62c6f2765af1f3b46c00c9b5894426835a05021c8b9c01eecb6dfb542711"),
                _hugging_face(*_TURBO, "tokenizer.json", 2710337, "297b13372ac43916285644fb9687add3cc62ee2a1adb60da3dc25cc94c1871fd"),
                _hugging_face(*_TURBO, "vocabulary.json", 1068114, "c69260f2ab26d659b7c398f9a2b2b48ed0df16c3b47d7326782fd9cba71690c1"),
            ),
        ),
        Package(
            "small",
            "Whisper small (speech)",
            "MIT",
            "models/whisper-small",
            (
                _hugging_face(*_SMALL, "model.bin", 483546902, "3e305921506d8872816023e4c273e75d2419fb89b24da97b4fe7bce14170d671"),
                _hugging_face(*_SMALL, "config.json", 2370, "b55496ac7940a7ae47d2c01eab40edfd8701feec1229d9cce3b40014383fb828"),
                _hugging_face(*_SMALL, "tokenizer.json", 2203239, "fb7b63191e9bb045082c79fd742a3106a12c99513ab30df4a0d47fa6cb6fd0ab"),
                _hugging_face(*_SMALL, "vocabulary.txt", 459861, "34ce3fe1c5041027b3f8d42912270993f986dbc4bb34cf27f951e34a1e453913"),
            ),
        ),
        Package(
            "gemma",
            "Gemma 4 E4B (translation)",
            "Apache-2.0",
            "models",
            (
                _hugging_face(
                    "unsloth/gemma-4-E4B-it-GGUF",
                    "bfc15c382204943c3a8fff0c750b94ae2364d7a3",
                    "gemma-4-E4B-it-Q4_K_M.gguf",
                    4977171584,
                    "85a896a047553e842f25297ee5b031d64ff30147d9c4af17b1e4b394cd1fab87",
                    "www.modelscope.ai/unsloth/gemma-4-E4B-it-GGUF",
                    "modelscope.cn/unsloth/gemma-4-E4B-it-GGUF",
                ),
            ),
        ),
        Package(
            "hy-mt3",
            "Hy-MT3 1.8B (translation)",
            "Apache-2.0",
            "models",
            (
                _hugging_face(
                    "tencent/Hy-MT3-1.8B-GGUF",
                    "02969629feae5b30a9c084179517a5de188f8862",
                    "Hy-MT3-1.8B-Q4_K_M.gguf",
                    1348432160,
                    "bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942",
                    "www.modelscope.ai/Tencent-Hunyuan/Hy-MT3-1.8B-GGUF",
                    "modelscope.cn/Tencent-Hunyuan/Hy-MT3-1.8B-GGUF",
                ),
            ),
        ),
        _llama(
            "cuda-13.5",
            "CUDA 13.5",
            845203565,
            ("llama-b13368-bin-win-cuda-13.5-x64.zip", 229711961, "587ec596e095bfdfa796197e47a8cd7116e580bf654d853f46fa5dd6e4efe70e"),
            ("cudart-llama-bin-win-cuda-13.5-x64.zip", 426314199, "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba"),
        ),
        _llama(
            "cuda-12.4",
            "CUDA 12.4",
            1442369309,
            ("llama-b13368-bin-win-cuda-12.4-x64.zip", 389543210, "3295675782a69300436556f588fc56c3bd09200c6c9a259aca1114c0bcd56654"),
            ("cudart-llama-bin-win-cuda-12.4-x64.zip", 391443627, "8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6"),
        ),
        _llama(
            "vulkan",
            "Vulkan",
            79745821,
            ("llama-b13368-bin-win-vulkan-x64.zip", 30696248, "77549767d85ad0fa04d8c5823394baad7b24ee032e2f444b065c65d51e125a07"),
        ),
    )
}


def named(path: str) -> Package | None:
    return next((p for p in PACKAGES.values() if p.path == path.replace("\\", "/")), None)


def package_of(path: str, root: Path) -> Package | None:
    """The package a path in the settings names, None for the administrator's own file. Setup never leaves a file with a wrong size
    under the final name, so such a file is the administrator's too: another version of the same model, for instance."""
    package = named(path)
    return None if package and any(size != file.size for file, size in _sizes(package, root)) else package


def cut_short(path: str, root: Path) -> str:
    """A file under a known name with fewer bytes than the known one: another version, or a copy that was interrupted."""
    package = named(path)
    for file, size in _sizes(package, root) if package else ():
        if package and size < file.size:
            option = "--speech" if len(package.files) > 1 else "--translation"
            return tr(
                "{} has {:,} bytes and the known file {:,}, so the copy may be incomplete. To replace it: deskcaption-server setup {} {}",
                file.name,
                size,
                file.size,
                option,
                package.id,
            )
    return ""


def _sizes(package: Package, root: Path) -> list[tuple[File, int]]:
    if package.unpack:
        return []
    paths = ((file, root / package.folder / file.name) for file in package.files)
    return [(file, path.stat().st_size) for file, path in paths if path.is_file()]
