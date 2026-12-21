/* rigexec_c: a flat C API over usdRig's USD-free .rigexec playback runtime.
 *
 * One rxc_rig plays one baked rig. Strings are UTF-8 and owned by the rig; a returned pointer
 * stays valid until the rig is closed unless noted. Functions that can fail return 0 and leave
 * the reason in rxc_last_error.
 *
 * Threading
 *   - A rig takes no locks. Every call on one rig comes from one thread at a time (any thread, but
 *     never two at once): one rig per character, or the host serialises the calls on it.
 *   - Rigs share nothing with each other: different rigs may be used on different threads at the
 *     same time, opened from the same file or not.
 *   - While rxc_execute runs, no other call may be made on that rig from any thread, and the
 *     buffers rxc_points_data returned before it must not be read (the execute may reuse them).
 *   - With rxc_set_task_dispatch, rxc_execute hands work to the host's dispatch callback, which
 *     may be called from the thread running rxc_execute and from threads running earlier tasks,
 *     several at once: it must be thread safe. Each task must be run exactly once, on any thread,
 *     and must not call back into the rig. rxc_execute returns only after the host's wait callback
 *     returns, and wait must not return before every task dispatched for that execute has
 *     finished, including tasks dispatched by tasks. Tasks never block on each other, so a wait
 *     that runs queued tasks itself (rather than sleeping) is safe and avoids idling. Results are
 *     bit-identical to the serial run.
 *   - Opening and closing touch only the rig being opened or closed.
 *
 * Conventions are usdRig's, unchanged: asset space as baked (the Biped is Y-up, centimetres,
 * right-handed), matrices as 16 doubles in row-major order for row vectors (translation in
 * elements 12..14). Converting to an engine's units and handedness is the caller's job.
 */
#ifndef RIGEXEC_C_H
#define RIGEXEC_C_H

#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32)
#  if defined(RIGEXEC_C_BUILD)
#    define RXC_API __declspec(dllexport)
#  else
#    define RXC_API __declspec(dllimport)
#  endif
#else
#  define RXC_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct rxc_rig rxc_rig;

/* Input value types (usdRig RrInputTag). rxc_set_input accepts the scalar ones. */
enum {
    RXC_DOUBLE = 0, RXC_FLOAT = 1, RXC_BOOL = 2, RXC_INT = 3, RXC_MATRIX4D = 4, RXC_TOKEN = 5,
    RXC_VEC3D = 6, RXC_VEC3F = 7, RXC_INT_ARRAY = 8, RXC_FLOAT_ARRAY = 9, RXC_DOUBLE_ARRAY = 10,
    RXC_VEC2F_ARRAY = 11, RXC_VEC3F_ARRAY = 12, RXC_VEC3D_ARRAY = 13, RXC_MATRIX4D_ARRAY = 14,
    RXC_TOKEN_ARRAY = 15, RXC_BOOL_ARRAY = 16, RXC_VEC3I = 17
};

/* The API's version: 2 adds task dispatch, the changed-points query and array inputs; 3 adds
 * control frames. */
#define RXC_API_VERSION 3
RXC_API int32_t rxc_api_version(void);

/* Library and pinned usdRig version, e.g. "rigexec_c 0.3.0 (usdRig d9d84d0)". */
RXC_API const char *rxc_version(void);

/* What this library was built against, for a host to show and to check files by: the usdRig commit
 * (the full hash, or "unknown" when the sources were not a git checkout) and the .rigexec format
 * version it plays (usdRig's RigExecFormatVersion; a file of another format fails to open, saying
 * which). Added within API version 3: a host that may load an older library looks the symbols up. */
RXC_API const char *rxc_usdrig_commit(void);
RXC_API int32_t rxc_rigexec_format(void);

/* Open a .rigexec image. The bytes are copied as needed; the caller may free them afterwards.
 * Returns NULL on failure and writes the reason to err (when err_capacity > 0). */
RXC_API rxc_rig *rxc_open(const uint8_t *bytes, size_t size, char *err, size_t err_capacity);
RXC_API rxc_rig *rxc_open_file(const char *utf8_path, char *err, size_t err_capacity);
RXC_API void rxc_close(rxc_rig *rig);
RXC_API const char *rxc_last_error(const rxc_rig *rig);

/* Inputs: every attribute the rig reads, sorted by path, e.g.
 * "/Biped/Rig/Main/Shot/Aux/Controls/M_Body.avars:ty". Inputs start at their bake-time values. */
RXC_API int32_t rxc_input_count(const rxc_rig *rig);
RXC_API const char *rxc_input_name(const rxc_rig *rig, int32_t index);
RXC_API int32_t rxc_input_type(const rxc_rig *rig, int32_t index);
RXC_API int32_t rxc_find_input(const rxc_rig *rig, const char *name);       /* -1 when absent */
RXC_API double rxc_input_default(const rxc_rig *rig, int32_t index);        /* scalar inputs */
RXC_API int32_t rxc_set_input(rxc_rig *rig, int32_t index, double value);   /* double/float/bool/int */
RXC_API void rxc_reset_inputs(rxc_rig *rig);

/* Array inputs (types RXC_INT_ARRAY .. RXC_BOOL_ARRAY), such as a mesh's faceVertexCounts and
 * faceVertexIndices, at their bake-time values: enough to build topology from the file alone.
 * rxc_input_array_size is the element count, -1 for a scalar input. rxc_input_array_data points
 * at the elements (int32, float, double, 2 floats, 3 floats, 3 doubles, 16 doubles, uint32 token
 * ids or uint8 bools, by type), valid until the rig is closed. rxc_input_int_array copies an int
 * array into out and returns the number of elements written (0 for any other type). */
RXC_API int32_t rxc_input_array_size(const rxc_rig *rig, int32_t index);
RXC_API const void *rxc_input_array_data(const rxc_rig *rig, int32_t index);
RXC_API int32_t rxc_input_int_array(const rxc_rig *rig, int32_t index, int32_t *out, int32_t capacity);

/* Task dispatch (see Threading above). dispatch(user, run, task) must arrange for run(task) to be
 * called once on some thread; wait(user) returns once every task dispatched for the execute in
 * progress has finished. Both NULL (the default) runs rxc_execute serially on the calling thread;
 * one NULL without the other is refused. Takes effect at the next rxc_execute. The rig keeps the
 * callbacks and user pointer until they are replaced or the rig is closed. */
typedef void (*rxc_task_fn)(void *task);
typedef void (*rxc_dispatch_fn)(void *user, rxc_task_fn run, void *task);
typedef void (*rxc_wait_fn)(void *user);
RXC_API int32_t rxc_set_task_dispatch(rxc_rig *rig, rxc_dispatch_fn dispatch, rxc_wait_fn wait, void *user);

/* Evaluate the rig over the inputs as set now. On failure the outputs keep their last values. */
RXC_API int32_t rxc_execute(rxc_rig *rig);

/* Deformed point arrays, one per moved mesh property, in path order, e.g.
 * "/Biped/Geom/body_geo.points". Data is xyz float32 and stays valid until the next
 * rxc_execute or rxc_close. */
RXC_API int32_t rxc_points_count(const rxc_rig *rig);
RXC_API const char *rxc_points_path(const rxc_rig *rig, int32_t index);
RXC_API int32_t rxc_points_size(const rxc_rig *rig, int32_t index);
RXC_API const float *rxc_points_data(const rxc_rig *rig, int32_t index);
/* 1 when the last successful rxc_execute changed array `index` (its bytes differ from what the
 * execute before it published), 0 when it did not, so a host uploads only what moved. After
 * rxc_open every array counts as changed; after a failed execute none does. */
RXC_API int32_t rxc_points_changed(const rxc_rig *rig, int32_t index);

/* Joints, in path order. rxc_joint_matrices writes 16 doubles per joint: kind 0 = posed frame,
 * 1 = rest frame, 2 = rest-to-pose skinning matrix; returns the number of joints written. */
RXC_API int32_t rxc_joint_count(const rxc_rig *rig);
RXC_API const char *rxc_joint_path(const rxc_rig *rig, int32_t index);
RXC_API int32_t rxc_joint_matrices(const rxc_rig *rig, int32_t kind, double *out, int32_t capacity);

/* Controls: every provider the rig publishes a control frame for (its animator handles and the
 * rig's internal controls), in the runtime's slot order. rxc_control_matrices writes 16 doubles
 * per control: the frame the last execute published for it, asset space, row-major for row
 * vectors, scale included; returns the number written. */
RXC_API int32_t rxc_control_count(const rxc_rig *rig);
RXC_API const char *rxc_control_path(const rxc_rig *rig, int32_t index);
RXC_API int32_t rxc_control_matrices(const rxc_rig *rig, double *out, int32_t capacity);

/* Messages the last rxc_execute produced (skipped movers, missing kernels). */
RXC_API int32_t rxc_diagnostic_count(const rxc_rig *rig);
RXC_API const char *rxc_diagnostic(const rxc_rig *rig, int32_t index);

#ifdef __cplusplus
}
#endif

#endif /* RIGEXEC_C_H */
