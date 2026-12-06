# Python 3.10 가상환경 + PyTorch(CPU) + ML-Agents 1.1.0 설치
#  ML-Agents 1.1.0 은 Python 3.10.1~3.10.12 만 지원한다. 3.10이 없으면:
#    py install 3.10        (Python install manager)  또는  python.org 에서 3.10.11 설치
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (-not (Test-Path .venv)) {
    $py310 = "$env:LOCALAPPDATA\Programs\Python\Python310\python.exe"
    if (Test-Path $py310) { & $py310 -m venv .venv } else { py -3.10 -m venv .venv }
}
$py = "$PSScriptRoot\.venv\Scripts\python.exe"
& $py -m pip install --upgrade pip
& $py -m pip install torch==2.2.2 --index-url https://download.pytorch.org/whl/cpu
& $py -m pip install -r requirements.txt
& $py -c "import mlagents_envs, torch; print('ok', torch.__version__)"
