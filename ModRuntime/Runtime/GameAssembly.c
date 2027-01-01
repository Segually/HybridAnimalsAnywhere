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
