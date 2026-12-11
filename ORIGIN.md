# Original launcher with ASTA12 SDK and in-place client startup

Base: source/launcher-original, commit daef7cb377f7678316087d11351959d6df9af2c5.

Retained ASTA12 changes: account format (1-20 letters/digits/underscore), native SDK callbacks and ASTA_LOCAL_AUTOLOGIN=1.

2026-12-11 resource-link correction: ClientRuntimePreparer now starts the selected ASTA12 game.bin in its own directory. It creates no private runtime, resource copy, junction or hard link. Before SDK and connection configuration installation, original bytes are backed up and verified under work/client-backups/asta12-<source-path-key>. game.bin and resource folders remain unchanged. Impact18 binary patches are not applied to ASTA12.

Other application source, UI and assets remain byte-identical to launcher-original, except the existing ASTA12 account validation and SDK source. Original launcher source is unchanged.

Checks/build logs: work/reports/asta12-no-resource-links-20261211.
Deliverable: delivery/launcher-asta12-no-links/幻想神域登录器.exe.

2026-12-11: Restored the original ApplyXigncodeBypassIfMatched helper verbatim. It remains uncalled by ASTA12 in-place startup; the original game.bin is not patched.

2026-12-11 extracted-source correction: restored the documented ASTA12 in-place preparer in qdq/xjsh-qdq-main; the extracted copy had retained the upstream junction-based startup. Verified client configuration backups now use LocalApplicationData/HxsyLauncher/client-backups instead of a fixed Z: path. Resource links and game.bin patching are not invoked by startup.
2026-12-11 user-requested change: removed the fixed game.bin SHA-256/version gate and fixed client hash metadata. File existence is still checked; hashes used to identify backups do not restrict the selected client.
