// Copyright (c) Meta Platforms, Inc. and affiliates.
using Meta.XR.Samples;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEngine;

namespace PassthroughCameraSamples.MultiObjectDetection.Editor
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    [CustomEditor(typeof(SentisInferenceRunManager))]
    public class SentisModelEditorConverter : UnityEditor.Editor
    {
        private const string FILEPATH = "Assets/PassthroughCameraApiSamples/MultiObjectDetection/SentisInference/Model/yolov9sentis.sentis";
        // Max boxes the model outputs. Also the max number of boxes that can be shown.
        private const int MAX_CANDIDATES = 100;
        private SentisInferenceRunManager m_targetClass;

        public void OnEnable()
        {
            m_targetClass = (SentisInferenceRunManager)target;
        }

        public override void OnInspectorGUI()
        {
            _ = DrawDefaultInspector();

            // IoU / score thresholds are applied at runtime (CPU NMS), so changing them
            // no longer requires regenerating the model.
            if (GUILayout.Button("Generate Yolo Sentis model"))
            {
                OnEnable(); // Get the latest values from the serialized object
                ConvertModel(); // convert the ONNX model to sentis
            }
        }

        private void ConvertModel()
        {
            //Load model
            var model = ModelLoader.Load(m_targetClass.OnnxModel);

            //Here we reduce the raw output of the model to the top-K candidate boxes.
            var graph = new FunctionalGraph();
            var input = graph.AddInput(model, 0);

            var modelOutput = Functional.Forward(model, input)[0];  // shape(1,N,85)
            // Following for yolo model. in (1, 84, N) out put shape
            var boxCoords = modelOutput[0, ..4, ..].Transpose(0, 1);
            var allScores = modelOutput[0, 4.., ..].Transpose(0, 1);
            var scores = Functional.ReduceMax(allScores, 1);        // shape=(N)
            var classIDs = Functional.ArgMax(allScores, 1);         // shape=(N)

            // Keep only the MAX_CANDIDATES highest-scoring boxes instead of running NMS in the model.
            // The model's NMS layer reads its result count back to the CPU synchronously, which
            // stalls the main thread. TopK has a fixed output size, so the whole model stays async.
            // Score filtering and NMS now run on the CPU in SentisInferenceRunManager.
            var topK = Functional.TopK(scores, MAX_CANDIDATES);             // [values, indices]
            var indices = topK[1];                                          // shape=(K)
            var indices2 = indices.Unsqueeze(-1).BroadcastTo(new[] { 4 });  // shape=(K,4)
            var labelIDs = classIDs.Gather(0, indices);                     // shape=(K)
            var coords = boxCoords.Gather(0, indices2);                     // shape=(K,4), center xywh
            var keptScores = topK[0];                                       // shape=(K)

            // Outputs: 0 = box coords, 1 = class IDs, 2 = confidence of each candidate box
            var modelFinal = graph.Compile(coords, labelIDs, keptScores);

            //Export the model to Sentis format
            ModelQuantizer.QuantizeWeights(QuantizationType.Uint8, ref modelFinal);
            ModelWriter.Save(FILEPATH, modelFinal);

            // refresh assets
            AssetDatabase.Refresh();
        }
    }
}
