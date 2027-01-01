#include <errno.h>
#include <stdint.h>

// The runtime and the game share one memory. From 256 MB up it belongs to the game, so .NET only gets what's below.
#define END ((uintptr_t)256 * 1024 * 1024)

extern char __heap_base;
static uintptr_t top;

uintptr_t *emscripten_get_sbrk_ptr()
{
	if (!top) top = (uintptr_t)&__heap_base;
	return &top;
}

void *sbrk(intptr_t amount)
{
	uintptr_t *at = emscripten_get_sbrk_ptr(), before = *at;
	amount = (amount + 15) & ~15;
	if (before + amount > END)
	{
		errno = ENOMEM;
		return (void *)-1;
	}
	*at = before + amount;
	return (void *)before;
}

int brk(void *to)
{
	if ((uintptr_t)to > END) return -1;
	*emscripten_get_sbrk_ptr() = (uintptr_t)to;
	return 0;
}

// What the code of mods sees as the code that called it. In a browser, .NET only looks at precompiled code for this and
// finds nothing. The runtime can also list interpreted code, which mods are. Everything precompiled is left out.
typedef int (*Walk)(void *method, int32_t native, int32_t il, int managed, void *data);
extern void mono_stack_walk_no_il(Walk each, void *data);
extern void **mono_get_runtime_callbacks(void);
extern int mono_get_frame_info(int32_t skip, void **method, void **location, int32_t *il, int32_t *native);

struct Search { int32_t left; void *method; int32_t native; };

static int next(void *method, int32_t native, int32_t il, int managed, void *data)
{
	struct Search *search = data;
	if (!managed || !method || search->left-- > 0) return 0;
	search->method = method; search->native = native;
	return 1;
}

// .NET counts three of its own methods, which aren't in the list because they are precompiled.
static int frame(int32_t skip, void **method, void **location, int32_t *il, int32_t *native)
{
	struct Search search = { skip - 3, 0, 0 };
	mono_stack_walk_no_il(next, &search);
	*location = 0; *il = 0; *native = search.native; *method = search.method;
	return search.method != 0;
}

int mods_fix_stack(void)
{
	void **callbacks = mono_get_runtime_callbacks();
	for (int i = 0; i < 64; i++)
		if (callbacks[i] == (void *)mono_get_frame_info) { callbacks[i] = (void *)frame; return 1; }
	return 0;
}
