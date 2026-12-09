@echo off
cd /d "%~dp0"
dotnet build backend\MedBridge.sln || exit /b 1
dotnet test backend\MedBridge.sln --no-build -m:1 --logger "trx;LogFileName=backend-tests.trx" || exit /b 1
call npm --prefix frontend run build || exit /b 1
pushd ai-service
..\.venv\Scripts\python.exe train.py || (popd & exit /b 1)
..\.venv\Scripts\python.exe -m pytest -q --junitxml=..\ai-test-results.xml || (popd & exit /b 1)
popd
.venv\Scripts\python.exe -m pytest -q tests --junitxml=integration-test-results.xml || exit /b 1
.venv\Scripts\python.exe tests\browser.py || exit /b 1
