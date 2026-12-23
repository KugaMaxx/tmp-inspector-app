// Copyright (c) Meta Platforms, Inc. and affiliates.
using System;
using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using Meta.XR.Samples;
using Unity.InferenceEngine;
using UnityEngine;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    public class SentisInferenceRunManager : MonoBehaviour
    {
        [Header("Sentis Model config")]
        [SerializeField] private Vector2Int m_inputSize = new(640, 640);
        [SerializeField] private BackendType m_backend = BackendType.CPU;
        [SerializeField] private ModelAsset m_sentisModel;
        [SerializeField] private int m_layersPerFrame = 25;
        [SerializeField] private TextAsset m_labelsAsset;
        public bool IsModelLoaded { get; private set; } = false;

        [Header("UI display references")]
        [SerializeField] private SentisInferenceUiManager m_uiInference;

        [Header("Post Processing")]
        [Tooltip("Two boxes overlapping more than this are treated as the same object; the lower-scoring one is removed.")]
        [SerializeField, Range(0, 1)] private float m_iouThreshold = 0.6f;
        [Tooltip("Boxes scoring below this are discarded.")]
        [SerializeField, Range(0, 1)] private float m_scoreThreshold = 0.23f;

        [Header("[Editor Only] Convert to Sentis")]
        public ModelAsset OnnxModel;
        [Space(40)]

        private Worker m_engine;
        private IEnumerator m_schedule;
        private bool m_started = false;
        private Tensor<float> m_input;
        private Model m_model;
        private int m_download_state = 0;
        private Tensor<float> m_output;
        private Tensor<int> m_labelIDs;
        private Tensor<float> m_pullOutput;
        private Tensor<int> m_pullLabelIDs;
        private Tensor<float> m_scores;
        private Tensor<float> m_pullScores;
        private bool m_isWaiting = false;
        private Pose m_imageCameraPose;
        // Set when input focus is lost (e.g. the system keyboard opens) while an inference is running:
        // its camera pose / depth may be invalid, so its boxes are dropped instead of drawn.
        private bool m_discardCurrent = false;
        private readonly List<int> m_candidates = new();
        private readonly List<int> m_kept = new();

        #region Unity Functions
        private IEnumerator Start()
        {
            // Wait for the UI to be ready because when Sentis load the model it will block the main thread.
            yield return new WaitForSeconds(0.05f);

            m_uiInference.SetLabels(m_labelsAsset);
            LoadModel();
        }

        private void Update()
        {
            if (m_started && !OVRManager.hasInputFocus)
            {
                m_discardCurrent = true;
            }
            InferenceUpdate();
        }

        private void OnDestroy()
        {
            if (m_schedule != null)
            {
                StopCoroutine(m_schedule);
            }
            m_input?.Dispose();
            m_engine?.Dispose();
        }
        #endregion

        #region Public Functions
        public void RunInference(PassthroughCameraAccess cameraAccess)
        {
            // If the inference is not running prepare the input
            if (!m_started)
            {
                m_imageCameraPose = cameraAccess.GetCameraPose();
                m_discardCurrent = false;
                // clean last input
                m_input?.Dispose();
                // Update Capture data
                Texture targetTexture = cameraAccess.GetTexture();
                m_uiInference.SetDetectionCapture(targetTexture);
                // Convert the texture to a Tensor and schedule the inference
                var textureTransform = new TextureTransform().SetDimensions(targetTexture.width, targetTexture.height, 3);
                m_input = new Tensor<float>(new TensorShape(1, 3, m_inputSize.x, m_inputSize.y));
                TextureConverter.ToTensor(targetTexture, m_input, textureTransform);
                m_schedule = m_engine.ScheduleIterable(m_input);
                m_download_state = 0;
                m_started = true;
            }
        }

        public bool IsRunning()
        {
            return m_started;
        }
        #endregion

        #region Inference Functions
        private void LoadModel()
        {
            // Load model
            var model = ModelLoader.Load(m_sentisModel);
            Debug.Log($"Sentis layers: {model.layers.Count}");
            Debug.Log($"Sentis model loaded correctly with iouThreshold: {m_iouThreshold} and scoreThreshold: {m_scoreThreshold}");

            // Create engine to run model
            m_engine = new Worker(model, m_backend);

            // Run a inference with a empty image to load the model in the memory and not pause the main thread.
            Texture m_loadingTexture = new Texture2D(m_inputSize.x, m_inputSize.y, TextureFormat.RGBA32, false);
            var textureTransform = new TextureTransform().SetDimensions(m_loadingTexture.width, m_loadingTexture.height, 3);
            m_input = new Tensor<float>(new TensorShape(1, 3, m_inputSize.x, m_inputSize.y));
            TextureConverter.ToTensor(m_loadingTexture, m_input, textureTransform);
            m_engine.Schedule(m_input);
            IsModelLoaded = true;
        }

        private void InferenceUpdate()
        {
            // Run the inference layer by layer to not block the main thread.
            if (m_started)
            {
                try
                {
                    if (m_download_state == 0)
                    {
                        var it = 0;
                        while (m_schedule.MoveNext())
                        {
                            if (++it % m_layersPerFrame == 0)
                                return;
                        }
                        m_download_state = 1;
                    }
                    else
                    {
                        // Get the result once all layers are processed
                        GetInferencesResults();
                    }
                }
                catch (Exception e)
                {
                    Debug.LogError($"Sentis error: {e.Message}");
                }
            }
        }

        private void PollRequestOuput()
        {
            // Get the output 0 (coordinates data) from the model output using Sentis pull request.
            m_pullOutput = m_engine.PeekOutput(0) as Tensor<float>;
            if (m_pullOutput.dataOnBackend != null)
            {
                m_pullOutput.ReadbackRequest();
                m_isWaiting = true;
            }
            else
            {
                Debug.LogError("Sentis: No data output m_output");
                m_download_state = 4;
            }
        }

        private void PollRequestLabelIDs()
        {
            // Get the output 1 (labels ID data) from the model output using Sentis pull request.
            m_pullLabelIDs = m_engine.PeekOutput(1) as Tensor<int>;
            if (m_pullLabelIDs.dataOnBackend != null)
            {
                m_pullLabelIDs.ReadbackRequest();
                m_isWaiting = true;
            }
            else
            {
                Debug.LogError("Sentis: No data output m_labelIDs");
                m_download_state = 4;
            }
        }

        private void GetInferencesResults()
        {
            // Get the different outputs in diferent frames to not block the main thread.
            switch (m_download_state)
            {
                case 1:
                    if (!m_isWaiting)
                    {
                        PollRequestOuput();
                    }
                    else
                    {
                        if (m_pullOutput.IsReadbackRequestDone())
                        {
                            m_output = m_pullOutput.ReadbackAndClone();
                            m_isWaiting = false;

                            if (m_output.shape[0] > 0)
                            {
                                Debug.Log("Sentis: m_output ready");
                                m_download_state = 2;
                            }
                            else
                            {
                                Debug.Log("Sentis: m_output empty");
                                m_download_state = 4;
                            }
                        }
                    }
                    break;
                case 2:
                    if (!m_isWaiting)
                    {
                        PollRequestLabelIDs();
                    }
                    else
                    {
                        if (m_pullLabelIDs.IsReadbackRequestDone())
                        {
                            m_labelIDs = m_pullLabelIDs.ReadbackAndClone();
                            m_isWaiting = false;

                            if (m_labelIDs.shape[0] > 0)
                            {
                                Debug.Log("Sentis: m_labelIDs ready");
                                // Read scores next
                                m_download_state = 6;
                            }
                            else
                            {
                                Debug.LogError("Sentis: m_labelIDs empty");
                                m_download_state = 4;
                            }
                        }
                    }
                    break;
                case 3:
                    if (m_discardCurrent)
                    {
                        Debug.Log("Sentis: input focus was lost during inference, discarding results");
                    }
                    else
                    {
                        m_uiInference.DrawUIBoxes(m_output, m_labelIDs, m_inputSize.x, m_inputSize.y, m_imageCameraPose, m_scores);
                    }
                    m_download_state = 5;
                    break;
                case 4:
                    m_uiInference.OnObjectDetectionError();
                    m_download_state = 5;
                    break;
                case 5:
                    m_download_state++;
                    m_started = false;
                    m_output?.Dispose();
                    m_labelIDs?.Dispose();
                    m_scores?.Dispose();
                    m_scores = null;
                    break;
                case 6:
                    if (!m_isWaiting)
                    {
                        m_pullScores = m_engine.PeekOutput(2) as Tensor<float>;
                        if (m_pullScores?.dataOnBackend != null)
                        {
                            m_pullScores.ReadbackRequest();
                            m_isWaiting = true;
                        }
                        else
                        {
                            m_download_state = 3;
                        }
                    }
                    else if (m_pullScores.IsReadbackRequestDone())
                    {
                        m_scores = m_pullScores.ReadbackAndClone();
                        m_isWaiting = false;
                        // The model outputs fixed top-K candidates; filter and NMS them on the CPU.
                        m_download_state = FilterAndSuppress() ? 3 : 4;
                    }
                    break;
            }
        }

        // Applies the score threshold and NMS to the top-K candidates, then replaces
        // m_output / m_labelIDs / m_scores with only the kept boxes, in the same layout as before.
        // Returns false if no box is left.
        private bool FilterAndSuppress()
        {
            if (m_scores == null)
            {
                return false;
            }

            var count = m_output.shape[0];
            m_candidates.Clear();
            for (var i = 0; i < count; i++)
            {
                if (m_scores[i] >= m_scoreThreshold)
                {
                    m_candidates.Add(i);
                }
            }
            // TopK output is already sorted by score, highest first, which greedy NMS relies on.
            m_kept.Clear();
            foreach (var i in m_candidates)
            {
                var keep = true;
                foreach (var k in m_kept)
                {
                    if (IoU(i, k) > m_iouThreshold)
                    {
                        keep = false;
                        break;
                    }
                }
                if (keep)
                {
                    m_kept.Add(i);
                }
            }

            var n = m_kept.Count;
            if (n == 0)
            {
                return false;
            }

            // Build compact tensors with only the kept boxes
            var coords = new float[n * 4];
            var labels = new int[n];
            var probs = new float[n];
            for (var j = 0; j < n; j++)
            {
                var i = m_kept[j];
                coords[j * 4 + 0] = m_output[i, 0];
                coords[j * 4 + 1] = m_output[i, 1];
                coords[j * 4 + 2] = m_output[i, 2];
                coords[j * 4 + 3] = m_output[i, 3];
                labels[j] = m_labelIDs[i];
                probs[j] = m_scores[i];
            }

            m_output.Dispose();
            m_labelIDs.Dispose();
            m_scores.Dispose();
            m_output = new Tensor<float>(new TensorShape(n, 4), coords);
            m_labelIDs = new Tensor<int>(new TensorShape(n), labels);
            m_scores = new Tensor<float>(new TensorShape(n), probs);
            return true;
        }

        // IoU of two candidate boxes in center xywh format.
        private float IoU(int a, int b)
        {
            var aMinX = m_output[a, 0] - m_output[a, 2] * 0.5f;
            var aMinY = m_output[a, 1] - m_output[a, 3] * 0.5f;
            var aMaxX = m_output[a, 0] + m_output[a, 2] * 0.5f;
            var aMaxY = m_output[a, 1] + m_output[a, 3] * 0.5f;
            var bMinX = m_output[b, 0] - m_output[b, 2] * 0.5f;
            var bMinY = m_output[b, 1] - m_output[b, 3] * 0.5f;
            var bMaxX = m_output[b, 0] + m_output[b, 2] * 0.5f;
            var bMaxY = m_output[b, 1] + m_output[b, 3] * 0.5f;

            var interW = Mathf.Max(0f, Mathf.Min(aMaxX, bMaxX) - Mathf.Max(aMinX, bMinX));
            var interH = Mathf.Max(0f, Mathf.Min(aMaxY, bMaxY) - Mathf.Max(aMinY, bMinY));
            var inter = interW * interH;
            var union = m_output[a, 2] * m_output[a, 3] + m_output[b, 2] * m_output[b, 3] - inter;
            return union > 0f ? inter / union : 0f;
        }
        #endregion
    }
}
