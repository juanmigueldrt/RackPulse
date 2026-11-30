using System.Runtime.CompilerServices;

// OPT-A2 · ORC-239: los helpers puros extraídos (internal) se prueban sin base de datos desde RackPulse.Tests.
[assembly: InternalsVisibleTo("RackPulse.Tests")]
