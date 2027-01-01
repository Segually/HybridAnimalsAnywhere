// The game's side of running mods in a browser. Only part of the modded build (WebGLBuild.BuildModded).
#include "il2cpp-config.h"
#include "il2cpp-api.h"
#include "vm/Class.h"
#include <emscripten.h>
#include <errno.h>
#include <sys/types.h>

// The modded build keeps parts of .NET that the normal one leaves out. They need these two, which Unity doesn't have in
// browsers. Nothing there can use them.
struct unitytls_tlsctx;
void unitytls_ssl_set_client_transport_id(unitytls_tlsctx*, const unsigned char*, unsigned long) { }

extern "C"
{

ssize_t sendfile(int, int, off_t*, size_t) { errno = EINVAL; return -1; }

// Adding a class to the game needs this, and the game doesn't offer it itself.
static void il2cpp_mod_class_init(Il2CppClass* type) { il2cpp::vm::Class::Init(type); }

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
	DO_API(void, il2cpp_mod_class_init, (Il2CppClass*));
#undef DO_API
#undef DO_API_NO_RETURN
	return functions;
}

}
