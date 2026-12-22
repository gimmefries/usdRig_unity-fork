// rigexec_c: flat C API over usdRig's RigExecRuntimeReader. See include/rigexec_c.h.
//
// Built against usdRig main (.rigexec format 80 and later; see CMakeLists.txt).

#include "rigexec_c.h"

#include "rigExecBinary/format.h"
#include "rigExecBuiltins/builtins.h"
#include "rigExecRuntime/runtime.h"

#include <algorithm>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <functional>
#include <memory>
#include <string>
#include <vector>

#ifndef RIGEXEC_C_USDRIG_COMMIT
#define RIGEXEC_C_USDRIG_COMMIT "unknown"
#endif
#ifndef RIGEXEC_C_USDRIG_COMMIT_SHORT
#define RIGEXEC_C_USDRIG_COMMIT_SHORT RIGEXEC_C_USDRIG_COMMIT
#endif

using rigExec::RigExecRuntimeJointMatrix;
using rigExec::RigExecRuntimeReader;
using rigExec::RrInputTag;
using rigExec::RrInputValue;

// The point getters hand out the runtime's own storage.
static_assert(sizeof(rigExec::RrVec3f) == 3 * sizeof(float), "RrVec3f is not three packed floats");
// Joint matrices are float32 (RrMat4r), widened to the API's doubles as they are copied out.
static_assert(sizeof(rigExec::RrMat4r) == 16 * sizeof(float), "RrMat4r is not sixteen packed floats");

struct rxc_rig {
    std::unique_ptr<RigExecRuntimeReader> reader;
    std::string error;
    // Joint paths in the order every joint getter reports them; filled by the first execute.
    std::vector<std::string> jointPaths;
    // The runtime's provider slots that publish a control frame, and their paths, in slot order;
    // filled by the first execute.
    std::vector<size_t> controlSlots;
    std::vector<std::string> controlPaths;
    // Each point array's path and bytes after the last successful execute, and whether that
    // execute changed them (rxc_points_changed).
    std::vector<std::string> pointPaths;
    std::vector<std::vector<rigExec::RrVec3f>> lastPoints;
    std::vector<uint8_t> changed;
    // The host's dispatcher, kept for the tasks the reader hands it.
    rxc_dispatch_fn dispatch = nullptr;
    rxc_wait_fn wait = nullptr;
    void *user = nullptr;
};

namespace {

void
WriteError(const std::string &message, char *err, size_t capacity)
{
    if (!err || capacity == 0) {
        return;
    }
    const size_t count = message.size() < capacity - 1 ? message.size() : capacity - 1;
    std::memcpy(err, message.data(), count);
    err[count] = '\0';
}

bool
ValidInput(const rxc_rig *rig, int32_t index)
{
    return rig && index >= 0 && size_t(index) < rig->reader->GetInputCount();
}

// Which point arrays the last execute changed: compared byte for byte with the copy kept from
// the execute before (the runtime may refill a published buffer in place, so its address says
// nothing). A change of which arrays are published counts every array as changed.
void
NoteChangedPoints(rxc_rig *rig)
{
    const std::vector<rigExec::RigExecRuntimePoints> &points = rig->reader->GetPoints();
    bool same = points.size() == rig->pointPaths.size();
    for (size_t i = 0; same && i < points.size(); ++i) {
        same = points[i].path == rig->pointPaths[i];
    }
    if (!same) {
        rig->pointPaths.clear();
        for (const rigExec::RigExecRuntimePoints &array : points) {
            rig->pointPaths.push_back(array.path);
        }
        rig->lastPoints.assign(points.size(), {});
        rig->changed.assign(points.size(), 1);
    }
    for (size_t i = 0; i < points.size(); ++i) {
        const std::vector<rigExec::RrVec3f> &now = points[i].points.Vector();
        std::vector<rigExec::RrVec3f> &before = rig->lastPoints[i];
        const bool differs = !same || now.size() != before.size() ||
                             std::memcmp(now.data(), before.data(), now.size() * sizeof(rigExec::RrVec3f)) != 0;
        rig->changed[i] = differs ? 1 : 0;
        if (differs) {
            before = now;
        }
    }
}

void
RunTask(void *task)
{
    std::unique_ptr<std::function<void()>> owned(static_cast<std::function<void()> *>(task));
    (*owned)();
}

bool
Execute(rxc_rig *rig)
{
    std::string error;
    if (!rig->reader->Execute(&error)) {
        rig->error = error.empty() ? "execute failed" : error;
        std::fill(rig->changed.begin(), rig->changed.end(), uint8_t(0));
        return false;
    }
    NoteChangedPoints(rig);
    if (rig->jointPaths.empty()) {
        for (const RigExecRuntimeJointMatrix &joint : rig->reader->GetJointMatrices()) {
            rig->jointPaths.push_back(joint.path);
        }
        const std::vector<rigExec::RigExecRuntimeProviderFrames> providers =
            rig->reader->GetProviderFramePublications();
        for (size_t slot = 0; slot < providers.size(); ++slot) {
            if (providers[slot].publicationRole & 2) {
                rig->controlSlots.push_back(slot);
                rig->controlPaths.push_back(providers[slot].path);
            }
        }
    }
    rig->error.clear();
    return true;
}

} // namespace

extern "C" {

int32_t
rxc_api_version(void)
{
    return RXC_API_VERSION;
}

const char *
rxc_version(void)
{
    return "rigexec_c " RIGEXEC_C_VERSION " (usdRig " RIGEXEC_C_USDRIG_COMMIT_SHORT ")";
}

const char *
rxc_usdrig_commit(void)
{
    return RIGEXEC_C_USDRIG_COMMIT;
}

int32_t
rxc_rigexec_format(void)
{
    return int32_t(rigExec::RigExecFormatVersion);
}

rxc_rig *
rxc_open(const uint8_t *bytes, size_t size, char *err, size_t err_capacity)
{
    if (!bytes || size == 0) {
        WriteError("no bytes to open", err, err_capacity);
        return nullptr;
    }
    std::string error;
    auto rig = std::make_unique<rxc_rig>();
    // A file's op nodes run through the op registry: the first Open of the process registers
    // usdRig's built-in type and op libraries (compiled into this library), later ones find them.
    rig->reader = RigExecRuntimeReader::Open(bytes, size, rigExec::RigExecBuiltinRegistrations(), &error);
    if (!rig->reader) {
        WriteError(error.empty() ? "not a readable .rigexec file" : error, err, err_capacity);
        return nullptr;
    }
    // A fresh reader's defaults reproduce the rig at its bake time; run them so that every
    // output is populated before the first caller-driven execute.
    if (!Execute(rig.get())) {
        WriteError(rig->error, err, err_capacity);
        return nullptr;
    }
    return rig.release();
}

rxc_rig *
rxc_open_file(const char *utf8_path, char *err, size_t err_capacity)
{
    if (!utf8_path) {
        WriteError("no path", err, err_capacity);
        return nullptr;
    }
    std::ifstream stream(std::filesystem::u8path(utf8_path), std::ios::binary | std::ios::ate);
    if (!stream) {
        WriteError(std::string("cannot read ") + utf8_path, err, err_capacity);
        return nullptr;
    }
    const std::streamoff size = stream.tellg();
    std::vector<uint8_t> bytes(size > 0 ? size_t(size) : 0);
    stream.seekg(0);
    if (!bytes.empty()) {
        stream.read(reinterpret_cast<char *>(bytes.data()), std::streamsize(bytes.size()));
    }
    if (!stream || bytes.empty()) {
        WriteError(std::string("cannot read ") + utf8_path, err, err_capacity);
        return nullptr;
    }
    return rxc_open(bytes.data(), bytes.size(), err, err_capacity);
}

void
rxc_close(rxc_rig *rig)
{
    delete rig;
}

const char *
rxc_last_error(const rxc_rig *rig)
{
    return rig ? rig->error.c_str() : "no rig";
}

int32_t
rxc_input_count(const rxc_rig *rig)
{
    return rig ? int32_t(rig->reader->GetInputCount()) : 0;
}

const char *
rxc_input_name(const rxc_rig *rig, int32_t index)
{
    return ValidInput(rig, index) ? rig->reader->GetInputInfo(size_t(index)).name.c_str() : "";
}

int32_t
rxc_input_type(const rxc_rig *rig, int32_t index)
{
    return ValidInput(rig, index) ? int32_t(rig->reader->GetInputInfo(size_t(index)).type) : -1;
}

int32_t
rxc_find_input(const rxc_rig *rig, const char *name)
{
    size_t index = 0;
    if (!rig || !name || !rig->reader->FindInput(name, &index)) {
        return -1;
    }
    return int32_t(index);
}

double
rxc_input_default(const rxc_rig *rig, int32_t index)
{
    if (!ValidInput(rig, index)) {
        return 0.0;
    }
    const RrInputValue &value = rig->reader->GetInputInfo(size_t(index)).defaultValue;
    switch (value.tag) {
    case RrInputTag::Double:
        return value.f64;
    case RrInputTag::Float:
        return double(value.f32);
    case RrInputTag::Bool:
        return value.boolean ? 1.0 : 0.0;
    case RrInputTag::Int:
        return double(value.i32);
    default:
        return 0.0;
    }
}

int32_t
rxc_set_input(rxc_rig *rig, int32_t index, double value)
{
    if (!ValidInput(rig, index)) {
        if (rig) {
            rig->error = "input index out of range";
        }
        return 0;
    }
    // Start from the input's current value so every member the runtime compares is initialised.
    RrInputValue held = rig->reader->GetInputValue(size_t(index));
    switch (rig->reader->GetInputInfo(size_t(index)).type) {
    case RrInputTag::Double:
        held.tag = RrInputTag::Double;
        held.f64 = value;
        break;
    case RrInputTag::Float:
        held.tag = RrInputTag::Float;
        held.f32 = float(value);
        break;
    case RrInputTag::Bool:
        held.tag = RrInputTag::Bool;
        held.boolean = value != 0.0;
        break;
    case RrInputTag::Int:
        held.tag = RrInputTag::Int;
        held.i32 = int32_t(std::llround(value));
        break;
    default:
        rig->error = "input " + rig->reader->GetInputInfo(size_t(index)).name + " is not a scalar";
        return 0;
    }
    std::string error;
    if (!rig->reader->SetInputAt(size_t(index), held, &error)) {
        rig->error = error;
        return 0;
    }
    return 1;
}

void
rxc_reset_inputs(rxc_rig *rig)
{
    if (rig) {
        rig->reader->ResetInputs();
    }
}

int32_t
rxc_input_array_size(const rxc_rig *rig, int32_t index)
{
    rigExec::RigExecRuntimeArray array;
    if (!ValidInput(rig, index) || !rig->reader->GetInputArrayAt(size_t(index), &array)) {
        return -1;
    }
    return int32_t(array.count);
}

const void *
rxc_input_array_data(const rxc_rig *rig, int32_t index)
{
    rigExec::RigExecRuntimeArray array;
    if (!ValidInput(rig, index) || !rig->reader->GetInputArrayAt(size_t(index), &array)) {
        return nullptr;
    }
    return array.data;
}

int32_t
rxc_input_int_array(const rxc_rig *rig, int32_t index, int32_t *out, int32_t capacity)
{
    rigExec::RigExecRuntimeArray array;
    if (!out || capacity <= 0 || !ValidInput(rig, index) ||
        !rig->reader->GetInputArrayAt(size_t(index), &array) || array.tag != RrInputTag::IntArray) {
        return 0;
    }
    const size_t count = array.count < size_t(capacity) ? array.count : size_t(capacity);
    if (count) {
        std::memcpy(out, array.data, count * sizeof(int32_t));
    }
    return int32_t(count);
}

int32_t
rxc_set_task_dispatch(rxc_rig *rig, rxc_dispatch_fn dispatch, rxc_wait_fn wait, void *user)
{
    if (!rig) {
        return 0;
    }
    if (!dispatch != !wait) {
        rig->error = "dispatch and wait are given together or not at all";
        return 0;
    }
    rig->dispatch = dispatch;
    rig->wait = wait;
    rig->user = user;
    if (!dispatch) {
        rig->reader->SetTaskDispatch({}, {});
        return 1;
    }
    rxc_rig *owner = rig;
    rig->reader->SetTaskDispatch(
        [owner](std::function<void()> task) {
            owner->dispatch(owner->user, &RunTask, new std::function<void()>(std::move(task)));
        },
        [owner]() { owner->wait(owner->user); });
    return 1;
}

int32_t
rxc_execute(rxc_rig *rig)
{
    return rig && Execute(rig) ? 1 : 0;
}

int32_t
rxc_points_count(const rxc_rig *rig)
{
    return rig ? int32_t(rig->reader->GetPoints().size()) : 0;
}

const char *
rxc_points_path(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->reader->GetPoints().size()) {
        return "";
    }
    return rig->reader->GetPoints()[size_t(index)].path.c_str();
}

int32_t
rxc_points_size(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->reader->GetPoints().size()) {
        return 0;
    }
    return int32_t(rig->reader->GetPoints()[size_t(index)].points.size());
}

const float *
rxc_points_data(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->reader->GetPoints().size()) {
        return nullptr;
    }
    return reinterpret_cast<const float *>(rig->reader->GetPoints()[size_t(index)].points.data());
}

int32_t
rxc_points_changed(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->changed.size()) {
        return 0;
    }
    return rig->changed[size_t(index)];
}

int32_t
rxc_joint_count(const rxc_rig *rig)
{
    return rig ? int32_t(rig->jointPaths.size()) : 0;
}

const char *
rxc_joint_path(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->jointPaths.size()) {
        return "";
    }
    return rig->jointPaths[size_t(index)].c_str();
}

int32_t
rxc_joint_matrices(const rxc_rig *rig, int32_t kind, double *out, int32_t capacity)
{
    if (!rig || !out || capacity <= 0) {
        return 0;
    }
    std::vector<RigExecRuntimeJointMatrix> owned;
    const std::vector<RigExecRuntimeJointMatrix> *joints = &rig->reader->GetJointMatrices();
    if (kind == 0) {
        owned = rig->reader->GetJointPoseMatrices();
        joints = &owned;
    } else if (kind == 1) {
        owned = rig->reader->GetJointRestMatrices();
        joints = &owned;
    } else if (kind != 2) {
        return 0;
    }
    const size_t count = joints->size() < size_t(capacity) ? joints->size() : size_t(capacity);
    for (size_t i = 0; i < count; ++i) {
        const float *m = (*joints)[i].matrix.data();
        for (int e = 0; e < 16; ++e) {
            out[16 * i + size_t(e)] = double(m[e]);
        }
    }
    return int32_t(count);
}

int32_t
rxc_control_count(const rxc_rig *rig)
{
    return rig ? int32_t(rig->controlPaths.size()) : 0;
}

const char *
rxc_control_path(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->controlPaths.size()) {
        return "";
    }
    return rig->controlPaths[size_t(index)].c_str();
}

int32_t
rxc_control_matrices(const rxc_rig *rig, double *out, int32_t capacity)
{
    if (!rig || !out || capacity <= 0) {
        return 0;
    }
    const size_t count = rig->controlSlots.size() < size_t(capacity) ? rig->controlSlots.size() : size_t(capacity);
    for (size_t i = 0; i < count; ++i) {
        uint8_t role = 0;
        rigExec::RrPointFrame frame;
        rig->reader->GetProviderFinalFrame(rig->controlSlots[i], &role, &frame);
        double *m = out + 16 * i;
        for (int axis = 0; axis < 3; ++axis) {
            for (int c = 0; c < 3; ++c) {
                // A point frame is the origin and the three axis DIRECTIONS, in asset space
                // (usdRig's RigExecRowBasisT reads points[1..3] as the rows of the frame's matrix).
                m[4 * axis + c] = double(frame.points[size_t(axis) + 1][c]);
            }
            m[4 * axis + 3] = 0.0;
        }
        for (int c = 0; c < 3; ++c) {
            m[12 + c] = double(frame.points[0][c]);
        }
        m[15] = 1.0;
    }
    return int32_t(count);
}

int32_t
rxc_diagnostic_count(const rxc_rig *rig)
{
    return rig ? int32_t(rig->reader->GetDiagnostics().size()) : 0;
}

const char *
rxc_diagnostic(const rxc_rig *rig, int32_t index)
{
    if (!rig || index < 0 || size_t(index) >= rig->reader->GetDiagnostics().size()) {
        return "";
    }
    return rig->reader->GetDiagnostics()[size_t(index)].c_str();
}

} // extern "C"
