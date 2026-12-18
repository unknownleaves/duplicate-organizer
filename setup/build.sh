#!/bin/sh
# Joins the app source into the single script that gets pasted into PowerShell.
cd "$(dirname "$0")/.." && cat setup/head.ps1 src/App.cs setup/tail.ps1 > install.ps1
