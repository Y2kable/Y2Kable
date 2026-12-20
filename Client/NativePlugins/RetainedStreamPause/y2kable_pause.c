/* SPDX-License-Identifier: LGPL-2.1-or-later
 * Keep VLC's ordinary input/decoder pause for Y2Kable's retained HLS streams.
 * VLC 3 adaptive live pause discards queued samples and resets PCR on resume;
 * our server retains unread segments, so that live-edge reset is unnecessary.
 */
#define MODULE_STRING "y2kable_pause"
#define MODULE_NAME y2kable_pause
#define __PLUGIN__ 1
#define N_(s) s
#include <winsock2.h>
#include <windows.h>
static inline int poll(struct pollfd *fds,unsigned count,int timeout) { return WSAPoll(fds,count,timeout); }
#include <vlc_common.h>
#include <vlc_plugin.h>
#include <vlc_demux.h>
#include <vlc_modules.h>

static int Demux(demux_t *demux) { return demux->p_next->pf_demux(demux->p_next); }
static int Control(demux_t *demux,int query,va_list args) {
    if(query==DEMUX_SET_PAUSE_STATE) {
        /* The input thread still pauses the decoder/output clocks. Keep the
         * adaptive queue intact; its normal buffer limit supplies backpressure. */
        bool paused=(bool)va_arg(args,int);
        msg_Dbg(demux,"Y2Kable retained-stream pause=%d",paused);
        return VLC_SUCCESS;
    }
    return demux->p_next->pf_control(demux->p_next,query,args);
}
static int Open(vlc_object_t *object) {
    demux_t *demux=(demux_t *)object;
    const char *(__cdecl *version)(void)=(void *)GetProcAddress(GetModuleHandleW(L"libvlc.dll"),"libvlc_get_version");
    if(!version || strncmp(version(),"3.0.23 ",7))return VLC_EGENERIC;
    if(!demux->p_next || !demux->p_next->p_module ||
       strcmp(module_get_object(demux->p_next->p_module),"adaptive"))return VLC_EGENERIC;
    demux->pf_demux=Demux;demux->pf_control=Control;
    msg_Dbg(demux,"Y2Kable retained-stream pause enabled");return VLC_SUCCESS;
}
vlc_module_begin()
    set_shortname("Y2Kable retained-stream pause")
    set_description("Preserve buffered HLS video across pause and resume")
    set_capability("demux_filter",0)
    set_callbacks(Open,NULL)
    add_shortcut("y2kable-pause")
vlc_module_end()
