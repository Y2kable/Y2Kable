/* Y2Kable live HLS boundary drain. SPDX-License-Identifier: LGPL-2.1-or-later.
 * Built against VideoLAN's matching 3.0.23 plugin SDK. This opt-in demux filter
 * drains the outgoing decoder before adaptive HLS resets the output clock.
 * Seeking/control calls bypass the drain; interrupted input exits promptly.
 */
#define MODULE_STRING "y2kable_drain"
#define MODULE_NAME y2kable_drain
#define __PLUGIN__ 1
#define N_(s) s
#include <winsock2.h>
#include <windows.h>
static inline int poll(struct pollfd *fds,unsigned count,int timeout) { return WSAPoll(fds,count,timeout); }
#include <vlc_common.h>
#include <vlc_plugin.h>
#include <vlc_demux.h>
#include <vlc_modules.h>
#include <vlc_interrupt.h>

typedef struct DrainContext {
    demux_t *demux;
    es_out_t *output;
    int (*original)(es_out_t *, int, va_list);
    struct DrainContext *next;
    volatile LONG references;
} DrainContext;
static SRWLOCK contexts_lock = SRWLOCK_INIT;
static DrainContext *contexts;
static _Thread_local DrainContext *demuxing;

static int Forward(DrainContext *ctx, int query, ...) {
    va_list ap;va_start(ap,query);
    int result=ctx->original(ctx->output,query,ap);
    va_end(ap);return result;
}
static int OutputControl(es_out_t *out, int query, va_list args) {
    AcquireSRWLockShared(&contexts_lock);
    DrainContext *ctx=contexts;
    while(ctx && ctx->output!=out)ctx=ctx->next;
    if(ctx)InterlockedIncrement(&ctx->references);
    ReleaseSRWLockShared(&contexts_lock);
    if(!ctx)return VLC_EGENERIC;
    if(query==ES_OUT_RESET_PCR && demuxing==ctx) {
        const ULONGLONG start=GetTickCount64();
        bool empty=false;
        /* VLC 3.0.23 src/input/es_out.h: SET_EOS is PRIVATE_START + 18.
         * GET_EMPTY alone does not flush the decoder's reordered frames or
         * the audio device. Signal the same drain used at ordinary file EOF.
         * Open refuses other VLC versions rather than guessing their ABI. */
        Forward(ctx,ES_OUT_PRIVATE_START+18);
        while(!vlc_killed() && GetTickCount64()-start<5000) {
            if(Forward(ctx,ES_OUT_GET_EMPTY,&empty)!=VLC_SUCCESS || empty)break;
            if(vlc_msleep_i11e(10000))break;
        }
        /* VLC 3's vout_IsEmpty checks only decoder_fifo: the render thread
         * can already have removed the final picture without displaying it.
         * Allow that in-flight frame to present before resetting its clock.
         * This short, interruptible grace also covers normal 24/25/30 fps. */
        if(empty && !vlc_killed())vlc_msleep_i11e(100000);
        msg_Dbg(ctx->demux,"Y2Kable boundary drain: %llu ms, empty=%d, interrupted=%d",
            (unsigned long long)(GetTickCount64()-start),empty,vlc_killed());
    }
    int result=ctx->original(out,query,args);
    InterlockedDecrement(&ctx->references);return result;
}
static int Demux(demux_t *demux) {
    DrainContext *previous=demuxing;
    demuxing=(DrainContext *)demux->p_sys;
    int result=demux->p_next->pf_demux(demux->p_next);
    demuxing=previous;return result;
}
static int Control(demux_t *demux,int query,va_list args) {
    return demux->p_next->pf_control(demux->p_next,query,args);
}
static int Open(vlc_object_t *object) {
    demux_t *demux=(demux_t *)object;
    demux_t *next=demux->p_next;
    const char *(__cdecl *version)(void)=(void *)GetProcAddress(GetModuleHandleW(L"libvlc.dll"),"libvlc_get_version");
    if(!version || strncmp(version(),"3.0.23 ",7))return VLC_EGENERIC;
    if(!next || !next->out || !next->p_module ||
       strcmp(module_get_object(next->p_module),"adaptive"))return VLC_EGENERIC;
    DrainContext *ctx=calloc(1,sizeof(*ctx));if(!ctx)return VLC_ENOMEM;
    ctx->demux=demux;ctx->output=next->out;ctx->original=next->out->pf_control;
    AcquireSRWLockExclusive(&contexts_lock);
    for(DrainContext *p=contexts;p;p=p->next)if(p->output==ctx->output) {
        ReleaseSRWLockExclusive(&contexts_lock);free(ctx);return VLC_EGENERIC;
    }
    ctx->next=contexts;contexts=ctx;ctx->output->pf_control=OutputControl;
    ReleaseSRWLockExclusive(&contexts_lock);
    demux->p_sys=(demux_sys_t *)ctx;demux->pf_demux=Demux;demux->pf_control=Control;
    msg_Dbg(demux,"Y2Kable live HLS boundary drain enabled");return VLC_SUCCESS;
}
static void Close(vlc_object_t *object) {
    demux_t *demux=(demux_t *)object;DrainContext *ctx=(DrainContext *)demux->p_sys;
    AcquireSRWLockExclusive(&contexts_lock);
    ctx->output->pf_control=ctx->original;
    DrainContext **link=&contexts;while(*link && *link!=ctx)link=&(*link)->next;
    if(*link)*link=ctx->next;
    ReleaseSRWLockExclusive(&contexts_lock);
    const ULONGLONG deadline=GetTickCount64()+6000;
    while(InterlockedCompareExchange(&ctx->references,0,0)) {
        if(GetTickCount64()>=deadline)return; /* interrupted callback: retain its small context safely */
        Sleep(1);
    }
    free(ctx);
}
vlc_module_begin()
    set_shortname("Y2Kable live transitions")
    set_description("Drain live HLS before resetting the playback clock")
    set_capability("demux_filter",0)
    set_callbacks(Open,Close)
    add_shortcut("y2kable-drain")
vlc_module_end()
