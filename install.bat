@echo off
title Dumpster Co-op
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0installer\install.ps1" %*
