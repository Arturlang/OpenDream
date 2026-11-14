@echo off
rem play.cmd <game_dir> [--by] [--recompile] [--no-build] : build, compile and run a game on OpenDream
python -I "%~dp0odh.py" play %*
