# Cheat-menu engine build

`cheat-menu.patch` goes on chenxiao07/KytyPS5 tag `v20261121` (commit 65433d2e, the engine of the launcher's runtime
0.2.2). It adds the F10 in-game cheat menu (set `KYTY_CHEAT_MENU=1` and pass a cheat file with `-Patch`; the launcher
does both when its engine is this build):

- every cheat of the cheat file can be switched on and off while playing (check boxes, with the mouse),
- items can be given (search the item list, pick, count, Give; or the give.txt list),
- the game is paused while the menu is open; Esc, F10 or the controller's B / Circle closes it,
- the launcher's "no memory savings" patch (MemoryCheck) is in the source, since its byte patch only fits the release.

`.github/workflows/cheat-menu-engine.yml` builds it on Windows (the engine's own recipe: LLVM 19.1.7, x86-64-v3) with
the launcher, and puts both exes on the `cheat-menu-build` branch. The engine is GPL-2.0 (its LICENSE); this patch is too.
