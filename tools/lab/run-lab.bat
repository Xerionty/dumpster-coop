@echo off
title Dumpster Co-op test lab
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0lab-runner.ps1" %*
