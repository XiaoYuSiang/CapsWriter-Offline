# coding: utf-8
"""
統一運算裝置解析與 DXGI / Vulkan 索引精準對齊模組

職責：
1. 透過 Windows DXGI (dxgi.dll) 與 Vulkan (vulkan-1.dll) 即時列舉本機 GPU，
   並以 8-byte LUID → (VendorId, DeviceId) → VendorId + 名稱 三層比對精準映射
   ONNX DirectML device_id 與 llama.cpp GGML_VK_VISIBLE_DEVICES 索引。
2. 計算防遊戲卡頓之 CPU 執行緒上限。
3. 在 llama.py 初始化前套用環境變數（含純 CPU 不載入 ggml-vulkan.dll 與
   Intel/AMD 內顯相容補丁）。
4. 提供 ONNX Runtime Session 含異常降級回 CPU 的統一建立函式。
5. 將實際生效的硬體與降級狀態寫入 logs/runtime_device.json 供控制面板顯示。
"""

import ctypes
import json
import os
import re
import struct
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple


VIRTUAL_GPU_KEYWORDS = (
    "microsoft basic",
    "microsoft remote",
    "citrix",
    "parsec",
    "virtual desktop",
    "teamviewer",
    "iddsampledriver",
    "mirage",
    "vmware svga",
    "qxl",
)

VENDOR_NVIDIA = 0x10DE
VENDOR_INTEL = 0x8086
VENDOR_AMD = 0x1002


@dataclass
class GpuAdapterInfo:
    name: str
    vendor_id: int
    pci_device_id: int
    luid_str: str
    is_discrete: bool
    dxgi_index: int = -1
    vk_index: int = -1
    dedicated_vram_gb: float = 0.0
    shared_mem_gb: float = 0.0

    @property
    def short_name(self) -> str:
        return format_short_gpu_name(self.name)


@dataclass
class ResolvedComputePlan:
    requested_mode: str = "auto"     # 'auto' | 'cpu' | 'igpu' | 'dgpu'
    effective_mode: str = "cpu"      # 'cpu' | 'igpu' | 'dgpu'
    onnx_provider: str = "CPU"       # 'CPU' | 'DML'
    dml_device_id: Optional[int] = None
    llm_use_gpu: bool = False
    vk_device_index: Optional[int] = None
    skip_vulkan_load: bool = True
    vk_disable_f16: bool = False
    vk_disable_coopmat: bool = False
    cpu_threads: int = 8
    device_name: str = "CPU"
    device_kind: str = "CPU"         # 'CPU' | 'iGPU' | 'dGPU'
    short_device_label: str = "CPU"
    fallback_occurred: bool = False
    fallback_reason: str = ""
    detected_gpus: List[GpuAdapterInfo] = field(default_factory=list)


_ACTIVE_PLAN: Optional[ResolvedComputePlan] = None


def set_active_plan(plan: Optional[ResolvedComputePlan]) -> None:
    global _ACTIVE_PLAN
    _ACTIVE_PLAN = plan


def get_active_plan() -> Optional[ResolvedComputePlan]:
    return _ACTIVE_PLAN


def format_short_gpu_name(name: str) -> str:
    """將完整顯卡名稱精簡為適合頂部狀態徽章顯示的短名稱。"""
    if not name:
        return "GPU"
    s = name.strip()
    s = re.sub(r"\(R\)|\(TM\)|®|™", "", s, flags=re.IGNORECASE)
    s = re.sub(r"^NVIDIA\s+GeForce\s+", "", s, flags=re.IGNORECASE)
    s = re.sub(r"^NVIDIA\s+", "", s, flags=re.IGNORECASE)
    s = re.sub(r"^AMD\s+Radeon\s+", "Radeon ", s, flags=re.IGNORECASE)
    s = re.sub(r"\bGraphics\b", "", s, flags=re.IGNORECASE)
    s = re.sub(r"\s+", " ", s).strip()
    return s or name.strip()


def _normalize_name(name: str) -> str:
    s = re.sub(r"\(R\)|\(TM\)|®|™", "", name or "", flags=re.IGNORECASE)
    return re.sub(r"\s+", " ", s).strip().lower()


def _is_virtual_gpu(name: str) -> bool:
    low = (name or "").lower()
    return any(k in low for k in VIRTUAL_GPU_KEYWORDS)


def _guess_is_discrete(name: str, vendor_id: int, ded_vram_gb: float) -> bool:
    low = (name or "").lower()
    if vendor_id == VENDOR_NVIDIA:
        return True
    if vendor_id == VENDOR_INTEL:
        return ("arc" in low) and (ded_vram_gb >= 3.5)
    if vendor_id == VENDOR_AMD:
        if ("radeon rx" in low or "radeon pro" in low or ded_vram_gb >= 3.5):
            if not any(k in low for k in ("radeon(tm) graphics", "780m", "680m", "890m")):
                return True
        return False
    return ded_vram_gb >= 3.5


def get_physical_core_count() -> int:
    """偵測實體 CPU 核心數（Windows 透過 GetLogicalProcessorInformationEx）。"""
    logical = os.cpu_count() or 8
    if sys.platform != "win32":
        return max(1, logical // 2)
    try:
        kernel32 = ctypes.windll.kernel32
        GetLogicalProcessorInformationEx = kernel32.GetLogicalProcessorInformationEx
        GetLogicalProcessorInformationEx.argtypes = [ctypes.c_int, ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint32)]
        GetLogicalProcessorInformationEx.restype = ctypes.c_bool

        buf_len = ctypes.c_uint32(0)
        GetLogicalProcessorInformationEx(0, None, ctypes.byref(buf_len))
        if buf_len.value == 0:
            return max(1, logical // 2)
        buf = ctypes.create_string_buffer(buf_len.value)
        if not GetLogicalProcessorInformationEx(0, buf, ctypes.byref(buf_len)):
            return max(1, logical // 2)

        raw = buf.raw[:buf_len.value]
        offset = 0
        cores = 0
        while offset + 8 <= len(raw):
            relationship, size = struct.unpack_from("<II", raw, offset)
            if size == 0:
                break
            if relationship == 0:  # RelationProcessorCore
                cores += 1
            offset += size
        if cores > 0:
            return cores
    except Exception:
        pass
    return max(1, logical // 2)


def compute_default_cpu_threads(configured_threads: int = 0) -> int:
    """計算 CPU 推論執行緒上限：0 表示自動防遊戲卡頓公式 min(max(4, cores//2), 8)。"""
    if configured_threads and int(configured_threads) > 0:
        return int(configured_threads)
    phys = get_physical_core_count()
    return min(max(4, phys // 2), 8)


# =========================================================================
# DXGI & Vulkan 原生列舉 (Windows)
# =========================================================================

class _GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", ctypes.c_uint32),
        ("Data2", ctypes.c_uint16),
        ("Data3", ctypes.c_uint16),
        ("Data4", ctypes.c_ubyte * 8),
    ]


class _DXGI_ADAPTER_DESC1(ctypes.Structure):
    _fields_ = [
        ("Description", ctypes.c_wchar * 128),
        ("VendorId", ctypes.c_uint32),
        ("DeviceId", ctypes.c_uint32),
        ("SubSysId", ctypes.c_uint32),
        ("Revision", ctypes.c_uint32),
        ("DedicatedVideoMemory", ctypes.c_size_t),
        ("DedicatedSystemMemory", ctypes.c_size_t),
        ("SharedSystemMemory", ctypes.c_size_t),
        ("AdapterLuidLow", ctypes.c_uint32),
        ("AdapterLuidHigh", ctypes.c_int32),
        ("Flags", ctypes.c_uint32),
    ]


def _enumerate_dxgi_adapters() -> List[Dict[str, Any]]:
    """呼叫 dxgi.dll 取得原始 DXGI 索引（即 DirectML device_id）與 LUID。"""
    results: List[Dict[str, Any]] = []
    if sys.platform != "win32":
        return results
    try:
        dxgi = ctypes.WinDLL("dxgi.dll")
        CreateDXGIFactory1 = dxgi.CreateDXGIFactory1
        CreateDXGIFactory1.argtypes = [ctypes.POINTER(_GUID), ctypes.POINTER(ctypes.c_void_p)]
        CreateDXGIFactory1.restype = ctypes.c_long

        # IID_IDXGIFactory1 = {770aae78-f26f-4dba-a829-253c83d1b387}
        iid = _GUID(
            0x770AAE78, 0xF26F, 0x4DBA,
            (ctypes.c_ubyte * 8)(0xA8, 0x29, 0x25, 0x3C, 0x83, 0xD1, 0xB3, 0x87),
        )
        factory_ptr = ctypes.c_void_p()
        hr = CreateDXGIFactory1(ctypes.byref(iid), ctypes.byref(factory_ptr))
        if hr != 0 or not factory_ptr.value:
            return results

        # COM vtable helpers
        def _vtable(ptr_val: int):
            return ctypes.cast(ptr_val, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p)))[0]

        f_vt = _vtable(factory_ptr.value)
        ReleaseProto = ctypes.WINFUNCTYPE(ctypes.c_ulong, ctypes.c_void_p)
        EnumAdapters1Proto = ctypes.WINFUNCTYPE(
            ctypes.c_long, ctypes.c_void_p, ctypes.c_uint32, ctypes.POINTER(ctypes.c_void_p)
        )
        GetDesc1Proto = ctypes.WINFUNCTYPE(
            ctypes.c_long, ctypes.c_void_p, ctypes.POINTER(_DXGI_ADAPTER_DESC1)
        )

        f_release = ReleaseProto(f_vt[2])
        f_enum1 = EnumAdapters1Proto(f_vt[12])

        idx = 0
        try:
            while True:
                adapter_ptr = ctypes.c_void_p()
                ehr = f_enum1(factory_ptr, idx, ctypes.byref(adapter_ptr))
                if ehr != 0 or not adapter_ptr.value:
                    break
                a_vt = _vtable(adapter_ptr.value)
                a_release = ReleaseProto(a_vt[2])
                a_get_desc1 = GetDesc1Proto(a_vt[10])
                desc = _DXGI_ADAPTER_DESC1()
                if a_get_desc1(adapter_ptr, ctypes.byref(desc)) == 0:
                    is_sw = bool(desc.Flags & 0x2)
                    name = (desc.Description or "").strip()
                    if not is_sw and name and not _is_virtual_gpu(name):
                        luid_str = f"{desc.AdapterLuidHigh & 0xFFFFFFFF:08X}_{desc.AdapterLuidLow:08X}"
                        results.append({
                            "dxgi_index": idx,
                            "name": name,
                            "vendor_id": int(desc.VendorId),
                            "pci_device_id": int(desc.DeviceId),
                            "luid_str": luid_str,
                            "dedicated_vram_gb": round(desc.DedicatedVideoMemory / 1073741824.0, 2),
                            "shared_mem_gb": round(desc.SharedSystemMemory / 1073741824.0, 2),
                        })
                a_release(adapter_ptr)
                idx += 1
        finally:
            f_release(factory_ptr)
    except Exception:
        pass
    return results


class _VkApplicationInfo(ctypes.Structure):
    _fields_ = [
        ("sType", ctypes.c_uint32),
        ("pNext", ctypes.c_void_p),
        ("pApplicationName", ctypes.c_char_p),
        ("applicationVersion", ctypes.c_uint32),
        ("pEngineName", ctypes.c_char_p),
        ("engineVersion", ctypes.c_uint32),
        ("apiVersion", ctypes.c_uint32),
    ]


class _VkInstanceCreateInfo(ctypes.Structure):
    _fields_ = [
        ("sType", ctypes.c_uint32),
        ("pNext", ctypes.c_void_p),
        ("flags", ctypes.c_uint32),
        ("pApplicationInfo", ctypes.POINTER(_VkApplicationInfo)),
        ("enabledLayerCount", ctypes.c_uint32),
        ("ppEnabledLayerNames", ctypes.c_void_p),
        ("enabledExtensionCount", ctypes.c_uint32),
        ("ppEnabledExtensionNames", ctypes.c_void_p),
    ]


class _VkPhysicalDeviceIDProperties(ctypes.Structure):
    _fields_ = [
        ("sType", ctypes.c_uint32),
        ("pNext", ctypes.c_void_p),
        ("deviceUUID", ctypes.c_ubyte * 16),
        ("driverUUID", ctypes.c_ubyte * 16),
        ("deviceLUID", ctypes.c_ubyte * 8),
        ("deviceNodeMask", ctypes.c_uint32),
        ("deviceLUIDValid", ctypes.c_uint32),
    ]


class _VkPhysicalDeviceProperties(ctypes.Structure):
    _fields_ = [
        ("apiVersion", ctypes.c_uint32),
        ("driverVersion", ctypes.c_uint32),
        ("vendorID", ctypes.c_uint32),
        ("deviceID", ctypes.c_uint32),
        ("deviceType", ctypes.c_uint32),
        ("deviceName", ctypes.c_char * 256),
        ("pipelineCacheUUID", ctypes.c_ubyte * 16),
        ("limits", ctypes.c_ubyte * 504),
        ("sparseProperties", ctypes.c_ubyte * 20),
    ]


class _VkPhysicalDeviceProperties2(ctypes.Structure):
    _fields_ = [
        ("sType", ctypes.c_uint32),
        ("pNext", ctypes.c_void_p),
        ("properties", _VkPhysicalDeviceProperties),
    ]


def _enumerate_vulkan_devices() -> List[Dict[str, Any]]:
    """呼叫 vulkan-1.dll 取得原始 Vulkan 裝置索引（即 GGML_VK_VISIBLE_DEVICES）與 LUID。"""
    results: List[Dict[str, Any]] = []
    if sys.platform != "win32":
        return results
    try:
        vk = ctypes.WinDLL("vulkan-1.dll")
        vkCreateInstance = vk.vkCreateInstance
        vkCreateInstance.argtypes = [
            ctypes.POINTER(_VkInstanceCreateInfo), ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p)
        ]
        vkCreateInstance.restype = ctypes.c_int32

        vkDestroyInstance = vk.vkDestroyInstance
        vkDestroyInstance.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
        vkDestroyInstance.restype = None

        vkEnumeratePhysicalDevices = vk.vkEnumeratePhysicalDevices
        vkEnumeratePhysicalDevices.argtypes = [
            ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint32), ctypes.c_void_p
        ]
        vkEnumeratePhysicalDevices.restype = ctypes.c_int32

        vkGetPhysicalDeviceProperties2 = vk.vkGetPhysicalDeviceProperties2
        vkGetPhysicalDeviceProperties2.argtypes = [
            ctypes.c_void_p, ctypes.POINTER(_VkPhysicalDeviceProperties2)
        ]
        vkGetPhysicalDeviceProperties2.restype = None

        app_info = _VkApplicationInfo()
        app_info.sType = 0
        app_info.apiVersion = (1 << 22) | (1 << 12)  # Vulkan 1.1

        create_info = _VkInstanceCreateInfo()
        create_info.sType = 1
        create_info.pApplicationInfo = ctypes.pointer(app_info)

        instance = ctypes.c_void_p()
        if vkCreateInstance(ctypes.byref(create_info), None, ctypes.byref(instance)) != 0 or not instance.value:
            return results

        try:
            count = ctypes.c_uint32(0)
            vkEnumeratePhysicalDevices(instance, ctypes.byref(count), None)
            if count.value == 0:
                return results
            devs = (ctypes.c_void_p * count.value)()
            if vkEnumeratePhysicalDevices(instance, ctypes.byref(count), devs) != 0:
                return results

            for i in range(count.value):
                id_props = _VkPhysicalDeviceIDProperties()
                id_props.sType = 1000071004
                props2 = _VkPhysicalDeviceProperties2()
                props2.sType = 1000059001
                props2.pNext = ctypes.cast(ctypes.pointer(id_props), ctypes.c_void_p)

                vkGetPhysicalDeviceProperties2(devs[i], ctypes.byref(props2))
                name = props2.properties.deviceName.decode("utf-8", errors="replace").strip("\x00 ").strip()
                luid_str = ""
                if id_props.deviceLUIDValid:
                    luid_bytes = bytes(id_props.deviceLUID)
                    luid_low, luid_high = struct.unpack("<Ii", luid_bytes)
                    luid_str = f"{luid_high & 0xFFFFFFFF:08X}_{luid_low:08X}"

                dev_type = int(props2.properties.deviceType)
                if dev_type == 4:  # VK_PHYSICAL_DEVICE_TYPE_CPU (software)
                    continue
                results.append({
                    "vk_index": i,
                    "name": name,
                    "vendor_id": int(props2.properties.vendorID),
                    "pci_device_id": int(props2.properties.deviceID),
                    "device_type": dev_type,  # 1=Integrated, 2=Discrete
                    "luid_str": luid_str,
                })
        finally:
            vkDestroyInstance(instance, None)
    except Exception:
        pass
    return results


def enumerate_aligned_gpus() -> List[GpuAdapterInfo]:
    """列舉本機硬體 GPU 並透過三層規則精準對齊 DXGI (DirectML) 與 Vulkan 索引。"""
    dxgi_list = _enumerate_dxgi_adapters()
    vk_list = _enumerate_vulkan_devices()

    matched_vk = set()
    gpus: List[GpuAdapterInfo] = []

    def _find_vk_match(d: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        # Tier 1: 8-byte LUID exact match
        if d["luid_str"]:
            for v in vk_list:
                if v["vk_index"] in matched_vk:
                    continue
                if v["luid_str"] and v["luid_str"].upper() == d["luid_str"].upper():
                    return v
        # Tier 2: (VendorId, DeviceId) exact match
        for v in vk_list:
            if v["vk_index"] in matched_vk:
                continue
            if v["vendor_id"] == d["vendor_id"] and v["pci_device_id"] == d["pci_device_id"]:
                return v
        # Tier 3: VendorId + normalized name match
        dn = _normalize_name(d["name"])
        for v in vk_list:
            if v["vk_index"] in matched_vk:
                continue
            if v["vendor_id"] == d["vendor_id"] and (_normalize_name(v["name"]) == dn or dn in _normalize_name(v["name"])):
                return v
        return None

    for d in dxgi_list:
        v = _find_vk_match(d)
        vk_idx = -1
        is_discrete = _guess_is_discrete(d["name"], d["vendor_id"], d["dedicated_vram_gb"])
        if v is not None:
            matched_vk.add(v["vk_index"])
            vk_idx = v["vk_index"]
            if v["device_type"] == 2:
                is_discrete = True
            elif v["device_type"] == 1:
                is_discrete = False

        gpus.append(GpuAdapterInfo(
            name=d["name"],
            vendor_id=d["vendor_id"],
            pci_device_id=d["pci_device_id"],
            luid_str=d["luid_str"],
            is_discrete=is_discrete,
            dxgi_index=d["dxgi_index"],
            vk_index=vk_idx,
            dedicated_vram_gb=d["dedicated_vram_gb"],
            shared_mem_gb=d["shared_mem_gb"],
        ))

    # Append any Vulkan-only devices not seen in DXGI
    for v in vk_list:
        if v["vk_index"] in matched_vk:
            continue
        is_discrete = (v["device_type"] == 2) if v["device_type"] in (1, 2) else _guess_is_discrete(v["name"], v["vendor_id"], 0.0)
        gpus.append(GpuAdapterInfo(
            name=v["name"],
            vendor_id=v["vendor_id"],
            pci_device_id=v["pci_device_id"],
            luid_str=v["luid_str"],
            is_discrete=is_discrete,
            dxgi_index=-1,
            vk_index=v["vk_index"],
        ))

    return gpus


def _select_matching_gpu(
    candidates: List[GpuAdapterInfo],
    target_luid: str,
    target_vendor_id: int,
    target_pci_id: int,
    target_name: str,
) -> Optional[GpuAdapterInfo]:
    if not candidates:
        return None
    if target_luid:
        for g in candidates:
            if g.luid_str and g.luid_str.upper() == target_luid.upper():
                return g
    if target_vendor_id and target_pci_id:
        for g in candidates:
            if g.vendor_id == target_vendor_id and g.pci_device_id == target_pci_id:
                return g
    if target_name:
        tn = _normalize_name(target_name)
        for g in candidates:
            gn = _normalize_name(g.name)
            if gn == tn or tn in gn or gn in tn:
                if not target_vendor_id or g.vendor_id == target_vendor_id:
                    return g
    return None


def _best_gpu(gpus: List[GpuAdapterInfo]) -> Optional[GpuAdapterInfo]:
    if not gpus:
        return None
    return sorted(
        gpus,
        key=lambda g: (
            1 if g.is_discrete else 0,
            2 if g.vendor_id == VENDOR_NVIDIA else (1 if g.vendor_id == VENDOR_AMD else 0),
            g.dedicated_vram_gb,
        ),
        reverse=True,
    )[0]


def resolve_compute_plan(server_config: Any, model_type: str, model_args_obj: Any = None) -> ResolvedComputePlan:
    """根據 ServerConfig 偏好與本機即時硬體探查，解析出無歧義的運算執行計畫。"""
    mode = str(getattr(server_config, "compute_device_mode", "auto") or "auto").strip().lower()
    target_name = str(getattr(server_config, "compute_device_name", "") or "").strip()
    target_vendor = int(getattr(server_config, "compute_device_vendor_id", 0) or 0)
    target_pci = int(getattr(server_config, "compute_device_pci_id", 0) or 0)
    target_luid = str(getattr(server_config, "compute_device_luid", "") or "").strip()
    cfg_threads = int(getattr(server_config, "compute_cpu_threads", 0) or 0)

    cpu_threads = compute_default_cpu_threads(cfg_threads)
    gpus = enumerate_aligned_gpus()

    plan = ResolvedComputePlan(
        requested_mode=mode,
        cpu_threads=cpu_threads,
        detected_gpus=gpus,
    )

    # 1. 純 CPU 模式：嚴格零 GPU 接觸
    if mode == "cpu":
        plan.effective_mode = "cpu"
        plan.onnx_provider = "CPU"
        plan.dml_device_id = None
        plan.llm_use_gpu = False
        plan.vk_device_index = None
        plan.skip_vulkan_load = True
        plan.device_name = "CPU"
        plan.device_kind = "CPU"
        plan.short_device_label = "CPU"
        set_active_plan(plan)
        return plan

    # 2. 指定內顯 (iGPU) 模式：嚴格禁止漏流至獨顯
    if mode == "igpu":
        igpus = [g for g in gpus if not g.is_discrete]
        chosen = _select_matching_gpu(igpus, target_luid, target_vendor, target_pci, target_name)
        if chosen is None and target_name and not igpus:
            chosen = None
        elif chosen is None and not target_name and igpus:
            chosen = igpus[0]
        elif chosen is None and target_name and igpus:
            # 指定的內顯名稱不符：若僅明確指定一個不存在的裝置，為確保安全與測試降級，退回 CPU
            plan.effective_mode = "cpu"
            plan.onnx_provider = "CPU"
            plan.dml_device_id = None
            plan.llm_use_gpu = False
            plan.vk_device_index = None
            plan.skip_vulkan_load = True
            plan.device_name = "CPU"
            plan.device_kind = "CPU"
            plan.short_device_label = "CPU"
            plan.fallback_occurred = True
            plan.fallback_reason = f"找不到指定的內顯裝置「{target_name}」，已安全降級至純 CPU 運算（避免佔用獨顯）"
            set_active_plan(plan)
            return plan

        if chosen is None:
            plan.effective_mode = "cpu"
            plan.onnx_provider = "CPU"
            plan.dml_device_id = None
            plan.llm_use_gpu = False
            plan.vk_device_index = None
            plan.skip_vulkan_load = True
            plan.device_name = "CPU"
            plan.device_kind = "CPU"
            plan.short_device_label = "CPU"
            plan.fallback_occurred = True
            plan.fallback_reason = "本機未偵測到可用內顯（iGPU），已安全降級至純 CPU 運算（避免佔用獨顯）"
            set_active_plan(plan)
            return plan

        plan.effective_mode = "igpu"
        plan.device_name = chosen.name
        plan.device_kind = "iGPU"
        plan.short_device_label = f"{chosen.short_name} (iGPU)"
        if chosen.dxgi_index >= 0:
            plan.onnx_provider = "DML"
            plan.dml_device_id = chosen.dxgi_index
        else:
            plan.onnx_provider = "CPU"
            plan.dml_device_id = None
            plan.fallback_occurred = True
            plan.fallback_reason = f"內顯 {chosen.short_name} 缺少 DXGI 介面，ONNX 已降級至 CPU"

        if chosen.vk_index >= 0:
            plan.llm_use_gpu = True
            plan.vk_device_index = chosen.vk_index
            plan.skip_vulkan_load = False
            plan.vk_disable_f16 = (chosen.vendor_id == VENDOR_INTEL)
            plan.vk_disable_coopmat = (chosen.vendor_id == VENDOR_AMD)
        else:
            plan.llm_use_gpu = False
            plan.vk_device_index = None
            plan.skip_vulkan_load = True
            plan.fallback_occurred = True
            plan.fallback_reason = (plan.fallback_reason + "；" if plan.fallback_reason else "") + (
                f"內顯 {chosen.short_name} 未偵測到 Vulkan 支援，LLM 已降級至 CPU（未佔用獨顯）"
            )
        set_active_plan(plan)
        return plan

    # 3. 指定獨顯 (dGPU) 模式
    if mode == "dgpu":
        dgpus = [g for g in gpus if g.is_discrete]
        chosen = _select_matching_gpu(dgpus, target_luid, target_vendor, target_pci, target_name)
        if chosen is None and not target_name and dgpus:
            chosen = _best_gpu(dgpus)
        if chosen is None:
            plan.effective_mode = "cpu"
            plan.onnx_provider = "CPU"
            plan.dml_device_id = None
            plan.llm_use_gpu = False
            plan.vk_device_index = None
            plan.skip_vulkan_load = True
            plan.device_name = "CPU"
            plan.device_kind = "CPU"
            plan.short_device_label = "CPU"
            plan.fallback_occurred = True
            plan.fallback_reason = f"找不到指定的獨顯裝置「{target_name or 'dGPU'}」，已安全降級至純 CPU 運算"
            set_active_plan(plan)
            return plan

        plan.effective_mode = "dgpu"
        plan.device_name = chosen.name
        plan.device_kind = "dGPU"
        plan.short_device_label = f"{chosen.short_name} (dGPU)"
        plan.onnx_provider = "DML" if chosen.dxgi_index >= 0 else "CPU"
        plan.dml_device_id = chosen.dxgi_index if chosen.dxgi_index >= 0 else None
        plan.llm_use_gpu = chosen.vk_index >= 0
        plan.vk_device_index = chosen.vk_index if chosen.vk_index >= 0 else None
        plan.skip_vulkan_load = not plan.llm_use_gpu
        set_active_plan(plan)
        return plan

    # 4. 自動模式 ('auto')：沿用既有自動策略，但明確對齊 DXGI/Vulkan 與真實硬體名稱
    want_onnx = str(getattr(model_args_obj, "onnx_provider", "DML") or "DML").upper() if model_args_obj else "DML"
    want_llm_gpu = bool(getattr(model_args_obj, "llm_use_gpu", True)) if model_args_obj else True

    best = _best_gpu(gpus)
    if best is None or (want_onnx == "CPU" and not want_llm_gpu):
        plan.effective_mode = "cpu"
        plan.onnx_provider = "CPU"
        plan.dml_device_id = None
        plan.llm_use_gpu = False
        plan.vk_device_index = None
        plan.skip_vulkan_load = True
        plan.device_name = "CPU"
        plan.device_kind = "CPU"
        plan.short_device_label = "CPU"
        set_active_plan(plan)
        return plan

    kind = "dGPU" if best.is_discrete else "iGPU"
    plan.effective_mode = "dgpu" if best.is_discrete else "igpu"
    plan.device_name = best.name
    plan.device_kind = kind
    plan.short_device_label = f"{best.short_name} ({kind})"
    if want_onnx == "DML" and best.dxgi_index >= 0:
        plan.onnx_provider = "DML"
        plan.dml_device_id = best.dxgi_index
    else:
        plan.onnx_provider = "CPU"
        plan.dml_device_id = None

    if want_llm_gpu and best.vk_index >= 0:
        plan.llm_use_gpu = True
        plan.vk_device_index = best.vk_index
        plan.skip_vulkan_load = False
        if not best.is_discrete:
            plan.vk_disable_f16 = (best.vendor_id == VENDOR_INTEL)
            plan.vk_disable_coopmat = (best.vendor_id == VENDOR_AMD)
    else:
        plan.llm_use_gpu = False
        plan.vk_device_index = None
        plan.skip_vulkan_load = True

    set_active_plan(plan)
    return plan


def apply_process_env(plan: ResolvedComputePlan, logger: Any = None) -> None:
    """在 llama.py 載入原生 DLL 之前，設定精準的 Vulkan / CPU-only 環境變數。"""
    if plan.skip_vulkan_load or not plan.llm_use_gpu or plan.vk_device_index is None:
        os.environ["CAPSWRITER_LLAMA_CPU_ONLY"] = "1"
        os.environ.pop("GGML_VK_VISIBLE_DEVICES", None)
    else:
        os.environ.pop("CAPSWRITER_LLAMA_CPU_ONLY", None)
        os.environ["GGML_VK_VISIBLE_DEVICES"] = str(int(plan.vk_device_index))

    if plan.vk_disable_f16:
        os.environ["GGML_VK_DISABLE_F16"] = "1"
    else:
        os.environ.pop("GGML_VK_DISABLE_F16", None)

    if plan.vk_disable_coopmat:
        os.environ["GGML_VK_DISABLE_COOPMAT"] = "1"
    else:
        os.environ.pop("GGML_VK_DISABLE_COOPMAT", None)

    if logger is not None:
        logger.info(
            f"[ComputeDevice] 請求模式={plan.requested_mode}, 生效模式={plan.effective_mode}, "
            f"目標={plan.short_device_label}, ONNX={plan.onnx_provider}(dml_id={plan.dml_device_id}), "
            f"LLM_GPU={plan.llm_use_gpu}(vk_idx={plan.vk_device_index}, skip_vk={plan.skip_vulkan_load}, "
            f"vk_no_f16={plan.vk_disable_f16}, vk_no_coopmat={plan.vk_disable_coopmat}), "
            f"CPU_Threads={plan.cpu_threads}"
        )


def create_ort_session_with_fallback(
    model_path: str,
    onnx_provider: str = "CPU",
    dml_device_id: Optional[int] = None,
    cpu_threads: Optional[int] = None,
    logger: Any = None,
    extra_trt_cache_dir: Optional[Path] = None,
) -> Tuple[Any, str, bool, str]:
    """
    統一建立 ONNX Runtime InferenceSession：
    - 嚴格傳入 {'device_id': int(dml_device_id)} 綁定指定 DirectML 裝置
    - 嚴格套用 intra_op_num_threads / inter_op_num_threads=1 / allow_spinning=0
    - 若 DML 建立失敗自動降級回 CPUExecutionProvider，不中斷服務
    回傳: (session, effective_provider_short, fell_back_to_cpu, fallback_reason)
    """
    import onnxruntime as ort

    plan = get_active_plan()
    eff_threads = int(cpu_threads) if cpu_threads else (plan.cpu_threads if plan else compute_default_cpu_threads(0))
    req_provider = (onnx_provider or "CPU").upper()

    def _build_opts() -> ort.SessionOptions:
        opts = ort.SessionOptions()
        opts.log_severity_level = 3
        opts.intra_op_num_threads = eff_threads
        opts.inter_op_num_threads = 1
        opts.add_session_config_entry("session.intra_op.allow_spinning", "0")
        opts.add_session_config_entry("session.inter_op.allow_spinning", "0")
        opts.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
        return opts

    available = ort.get_available_providers()
    providers: List[Any] = ["CPUExecutionProvider"]

    if req_provider in ("TRT", "TENSORRT") and "TensorrtExecutionProvider" in available:
        cache_dir = extra_trt_cache_dir or (Path(model_path).parent / "trt_cache")
        providers.insert(0, ("TensorrtExecutionProvider", {
            "trt_fp16_enable": True,
            "trt_engine_cache_enable": True,
            "trt_engine_cache_path": str(cache_dir),
        }))
    elif req_provider == "DML" and "DmlExecutionProvider" in available:
        dev_id = 0 if dml_device_id is None else int(dml_device_id)
        providers.insert(0, ("DmlExecutionProvider", {"device_id": dev_id}))
    elif req_provider == "CUDA" and "CUDAExecutionProvider" in available:
        providers.insert(0, "CUDAExecutionProvider")

    if logger is not None:
        logger.info(
            f"[ONNX] 載入模型: {os.path.basename(str(model_path))} "
            f"(Providers: {providers}, CPU Threads: {eff_threads})"
        )

    try:
        sess = ort.InferenceSession(str(model_path), sess_options=_build_opts(), providers=providers)
        active = sess.get_providers()[0] if sess.get_providers() else "CPUExecutionProvider"
        if req_provider == "DML" and active != "DmlExecutionProvider":
            reason = f"DirectML (device_id={dml_device_id}) 未生效，已自動退回 CPU"
            if logger is not None:
                logger.warning(f"[ONNX] {reason}")
            return sess, "CPU", True, reason
        eff = "DML" if active == "DmlExecutionProvider" else ("CUDA" if active == "CUDAExecutionProvider" else "CPU")
        return sess, eff, False, ""
    except Exception as e:
        if req_provider == "CPU":
            raise
        reason = f"ONNX {req_provider} (device_id={dml_device_id}) 初始化失敗 ({e})，已安全降級至 CPU"
        if logger is not None:
            logger.warning(f"[ONNX] {reason}")
        sess = ort.InferenceSession(str(model_path), sess_options=_build_opts(), providers=["CPUExecutionProvider"])
        return sess, "CPU", True, reason


def write_runtime_device_status(
    base_dir: Path,
    model_type: str,
    plan: ResolvedComputePlan,
    actual_onnx_backend: str,
    actual_llm_backend: str,
    fallback_occurred: bool,
    fallback_reason: str,
) -> None:
    """將實際生效的運算裝置資訊寫入 logs/runtime_device.json 供控制面板讀取顯示。"""
    try:
        logs_dir = Path(base_dir) / "logs"
        logs_dir.mkdir(parents=True, exist_ok=True)
        out_path = logs_dir / "runtime_device.json"

        both_cpu = (actual_onnx_backend.upper() == "CPU") and (actual_llm_backend.upper() in ("CPU", "NONE", ""))
        eff_mode = "cpu" if both_cpu else plan.effective_mode
        eff_kind = "CPU" if both_cpu else plan.device_kind
        eff_label = "CPU" if both_cpu else plan.short_device_label

        payload = {
            "pid": os.getpid(),
            "parent_pid": os.getppid(),
            "model_type": model_type,
            "requested_mode": plan.requested_mode,
            "effective_mode": eff_mode,
            "onnx_backend": actual_onnx_backend,
            "onnx_device_id": plan.dml_device_id if actual_onnx_backend.upper() == "DML" else -1,
            "llm_backend": actual_llm_backend,
            "llm_vk_index": plan.vk_device_index if actual_llm_backend.upper() == "VULKAN" else -1,
            "device_name": "CPU" if both_cpu else plan.device_name,
            "device_kind": eff_kind,
            "short_device_label": eff_label,
            "cpu_threads": plan.cpu_threads,
            "fallback_occurred": bool(fallback_occurred or plan.fallback_occurred),
            "fallback_reason": "; ".join(
                [r for r in [plan.fallback_reason, fallback_reason] if r]
            ),
            "timestamp": time.strftime("%Y-%m-%d %H:%M:%S"),
        }
        tmp_path = out_path.with_suffix(".json.tmp")
        tmp_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
        os.replace(str(tmp_path), str(out_path))
    except Exception:
        pass
