#ifndef DEEPCW_API_H
#define DEEPCW_API_H

/*
 * C ABI for the Thetis CWX DeepCW decoder.
 *
 * The engine and the model are the DeepCW decoder from cw-skimmer
 * (AGPL-3.0). Feed mono receiver audio. The tone at pitch_hz is shifted
 * to the middle of the model band and resampled to the model rate.
 * Inference runs on a background thread.
 *
 * Rebuild the x64 DLL from this directory. ONNX Runtime headers are the
 * cw-skimmer third_party/onnxruntime/include tree. The DLL loads
 * onnxruntime.dll from the directory that contains Thetis.exe.
 *
 *   x86_64-w64-mingw32-g++ -shared -O2 -std=c++17 -static-libstdc++ -static-libgcc \
 *     -I. -I/home/ka6s/cw-skimmer/cw-skimmer/third_party/onnxruntime/include \
 *     -Wl,--export-all-symbols -o x64/deepcw.dll \
 *     deepcw_api.cpp deepcw_session.cpp deepcw_engine.cpp
 *   x86_64-w64-mingw32-strip --strip-unneeded x64/deepcw.dll
 *
 * The DLL also needs libwinpthread-1.dll from the MinGW sysroot beside it.
 * There is no x86 build: ONNX Runtime 1.31 is x64 only.
 */

#ifdef __cplusplus
extern "C" {
#endif

typedef struct DeepCwApi DeepCwApi;

/* model_path or metadata_path may be null when the files were not found.
   The model loads on a background thread. */
DeepCwApi *deepcw_api_create(const char *model_path, const char *metadata_path);
void deepcw_api_destroy(DeepCwApi *api);

/* 1 when the model can decode, 0 while it loads, -1 on failure.
   note is empty when ready. Otherwise it is "loading model" or the error. */
int deepcw_api_status(DeepCwApi *api, char *note, int note_cap);

/* Mono receiver audio. pitch_hz is the tone in that audio.
   A sample-rate or pitch change drops the transcript and the filter state. */
void deepcw_api_tune(DeepCwApi *api, double sample_rate, double pitch_hz);

/* Drop the transcript and the filter state. The model stays loaded. */
void deepcw_api_reset(DeepCwApi *api);

/* Queue mono samples. Safe to call from the UI thread. */
void deepcw_api_process(DeepCwApi *api, const float *samples, int count);

/* Transcript since the last tune or reset. Newest characters are kept
   when they do not fit. Returns the count written, not counting the NUL. */
int deepcw_api_text(DeepCwApi *api, char *buf, int cap);

#ifdef __cplusplus
}
#endif

#endif
