@echo off
chcp 65001 >nul
cd /d "%~dp0"

rem 依赖检查：缺什么就装什么（首次运行会慢一点）
python -c "import fastapi, uvicorn, cv2, numpy" 2>nul
if errorlevel 1 (
    echo 正在安装 Python 依赖...
    python -m pip install -r requirements.txt
)

echo 启动 Lucy V-TON 本地推理服务（127.0.0.1:8765）...
python vton_service.py

echo.
echo 服务已退出。按任意键关闭窗口。
pause >nul
