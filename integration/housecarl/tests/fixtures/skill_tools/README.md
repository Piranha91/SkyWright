# Named-server tool schemas for controlled checks

Captured once from the pinned server (0ddd0592) with a synthetic private instance.
Only initialize and tools/list were sent; no tools/call or Nexus request was made.
The six tools named by this module's skill are selected unchanged from the full
response. provenance.json records the full response hash and command.

This fixture is for typo and controlled-stdio tests only. The normal skill check
asks a server explicitly named by WB_HOUSECARL_LAUNCH; without one it reports MCP
lines unchecked. It never silently substitutes these schemas.
