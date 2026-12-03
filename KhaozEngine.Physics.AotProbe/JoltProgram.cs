using System.Runtime.CompilerServices;
using KhaozEngine.NativeSmoke;

return !RuntimeFeature.IsDynamicCodeSupported && PhysicsSmoke.JoltQueriesSucceed() ? 0 : 1;
