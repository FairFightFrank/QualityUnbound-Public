// Use the installed MonoMod.Utils attribute; do not export another copy of it.
// Precompiled assemblies avoid LuaCs' generated import ambiguity when another
// enabled mod also defines System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute.
[assembly:System.Runtime.CompilerServices.IgnoresAccessChecksTo("BarotraumaCore")]
[assembly:System.Runtime.CompilerServices.IgnoresAccessChecksTo("Barotrauma")]
[assembly:System.Runtime.CompilerServices.IgnoresAccessChecksTo("DedicatedServer")]
