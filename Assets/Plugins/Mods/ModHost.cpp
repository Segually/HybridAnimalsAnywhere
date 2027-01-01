// The game's side of running mods in a browser. Only part of the modded build (WebGLBuild.BuildModded).
#include "il2cpp-config.h"
#include "il2cpp-api.h"
#include <emscripten.h>

extern "C"
{

struct ModHostFunction { const char* name; void* pointer; };
static ModHostFunction functions[256];

// The functions that mods' libraries expect from the game, as they are on Android. Ends with one without a name.
EMSCRIPTEN_KEEPALIVE const ModHostFunction* ModHostFunctions()
{
	int count = 0;
#undef DO_API_NO_RETURN
#define DO_API(r, n, p) functions[count].name = #n, functions[count++].pointer = (void*)n
#define DO_API_NO_RETURN(r, n, p) DO_API(r, n, p)
#include "il2cpp-api-functions.h"
#undef DO_API
#undef DO_API_NO_RETURN
	return functions;
}

}
