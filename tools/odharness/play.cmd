@echo off
rem play.cmd <game_dir> [--by] [--recompile] [--no-build] [--detach] : build, compile and run a game on OpenDream.
rem In a terminal it stays with the server: the server log is shown, Ctrl+C stops server and client. --detach returns at once.
python -I "%~dp0odh.py" play %*
