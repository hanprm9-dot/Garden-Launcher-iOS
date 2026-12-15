# Kiểm tra hồi quy 3.0.11

Chạy từ `GardenLauncher-iOS/`. Cần Python 3, C compiler (`cc`) và .NET SDK 8. Các fixture trong Git chỉ chứa dữ liệu tổng hợp, không chứa DLL/game/IPA.

```sh
dotnet run --project tests/SaveRestoreRegression
python3 tests/native_jit_regression.py
python3 tests/harmony_discovery_regression.py
```

`harmony_discovery_regression.py` nhận `--dotnet /path/to/dotnet`. Hai bài Python nhận `--source /path/to/original-source` để chạy cùng kiểm tra trên mã trước sửa. Chỉ thay nguồn liệt kê assembly trong fixture discovery; logic phát hiện Harmony được trích trực tiếp từ `ModEntry.cs`. Fixture native trích các hàm thật từ `main_jit.m`, mock Mono/iOS và kiểm tra bookkeeping cùng các word lệnh ARM64. Nó không thực thi ARM64 hoặc kiểm tra quyền W^X trên iPhone.

Sau khi dựng DLL bằng `scripts/patch_harmony_v3`, kiểm tra các helper IL **được sinh thật**:

```sh
dotnet run --project tests/HarmonyIlRegression \
  -p:CECEL_PATH=/path/to/Mono.Cecil.dll -- /path/to/v3-MonoMod.Common.dll
```

Fixture kiểm tra phân loại consumer, conversion và thực thi phép tính trên mảng byte/short/int/float/double, với cả hai thứ tự toán hạng. Không thực thi fixture nếu bước kiểm tra phát hiện IL sai: runtime desktop có thể chấp nhận IL không hợp lệ và làm hỏng bộ nhớ thay vì ném exception. Kết quả desktop không thay thế việc chạy Harmony trong Mono iOS.

Sau khi đóng gói, kiểm tra chéo **ba** IPA với DLL của lần build đó:

```sh
python3 tests/verify_ipa.py \
  --managed-dir /path/to/patched-dlls \
  --mobile-dll /path/to/SDVMobileControls.dll \
  --json /path/to/candidate-verification.json \
  /path/to/Garden-Launcher-3.0.11-*.ipa
```

Script kiểm tra ZIP/CRC, bundle/build/minimum iOS/scene, các bản sao DLL, không kèm game, Mach-O/signature/chained fixups và sáu fingerprint mã runtime 0% JIT lấy trực tiếp từ `HarmonyEngine.m`. Đây là kiểm chứng artifact, không phải chứng nhận chạy trên mọi OS/chip.

Build có thể dùng `GARDEN_IOS_SDK`, `GARDEN_IOS_ZIG`, `GARDEN_IOS_LLD`, `GARDEN_BASE_IPA`, `GARDEN_CLEAN_UI_DIR`, `GARDEN_JIT_ROOT`, `GARDEN_JIT_OUT_DIR`, `GARDEN_ZSIGN` để trỏ dependency ngoài repo. `GARDEN_MOBILE_CONTROLS_DLL` chọn DLL mới trong cả hai packager, hữu ích khi build C# với output riêng. PowerShell v7 dùng `TEMP` cho các thư mục `sdv-clean-ui` và `sdv-viewport`; `GARDEN_BASE_IPA` cũng áp dụng khi tự trích reference còn thiếu.
