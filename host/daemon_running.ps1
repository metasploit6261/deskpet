# 检查 PC 守护进程（nus_client.py）是否已经在跑：在跑退出码 0，否则 1。
# 供 start_deskpet.bat 使用。
$ErrorActionPreference = 'SilentlyContinue'
$procs = Get-CimInstance Win32_Process -Filter "Name='python.exe'" |
    Where-Object { $_.CommandLine -like '*nus_client.py*' }
if ($procs) { exit 0 } else { exit 1 }
