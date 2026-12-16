"""python tools/export_legacy_models.py PATH_TO_Autopilot-AzurPromilia

Requires numpy, opencv-python-headless, onnx and onnxruntime. Use only a trusted
legacy checkout: verification imports its original NumPy classifier read-only.
"""
import argparse
import hashlib
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

import cv2
import numpy as np
import onnx
from onnx import helper as h, numpy_helper
import onnxruntime as ort


def graph(params, name, classes):
    nodes = []
    x = 'rgb'
    for key in ('1', '2', '3c'):
        conv, relu = 'conv' + key, 'relu' + key
        nodes.append(h.make_node('Conv', [x, 'w' + key, 'b' + key], [conv], strides=[2, 2]))
        nodes.append(h.make_node('Relu', [conv], [relu]))
        x = relu
    nodes.extend([
        h.make_node('Flatten', [x], ['features']),
        h.make_node('Gemm', ['features', 'w3', 'b3'], ['logits'], transB=1),
        h.make_node('Softmax', ['logits'], ['probabilities'], axis=1),
    ])
    network = h.make_graph(nodes, name,
        [h.make_tensor_value_info('rgb', onnx.TensorProto.FLOAT, ['N', 3, 32, 32])],
        [h.make_tensor_value_info('probabilities', onnx.TensorProto.FLOAT, ['N', 4])],
        [numpy_helper.from_array(value, key) for key, value in params.items()])
    model = h.make_model(network, opset_imports=[h.make_opsetid('', 17)], ir_version=9)
    h.set_model_props(model, {'classes': ','.join(classes), 'source': name})
    onnx.checker.check_model(model)
    return model


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('checkout', type=Path)
    root = parser.parse_args().checkout.resolve()
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(root))
    from src.perception.icon_cnn4 import IconCnn4Classifier
    from src.perception.tiny_model import probabilities

    assets = root / 'assets/map'
    output = Path(os.environ['LOCALAPPDATA']) / 'APAP-Next/data/models'
    output.mkdir(parents=True, exist_ok=True)
    # Real icon crops, not game detection benchmarks. Both paths take RGB NCHW / 255.
    patches = []
    for file in ('egg_icon_rgba', 'special_kibo_core8_source', 'egg_world_buoy_rgba', 'special_world_buoy_rgba'):
        bgr = cv2.imdecode(np.fromfile(assets / (file + '.png'), np.uint8), cv2.IMREAD_COLOR)
        patches.append(cv2.resize(bgr, (32, 32), interpolation=cv2.INTER_AREA))
    batch = np.stack(patches)[:, :, :, ::-1].transpose(0, 3, 1, 2).astype(np.float32) / 255

    with TemporaryDirectory(dir=output) as tmp:
        for name in ('special_kibo_cnn', 'world_buoy_cnn'):
            path = assets / (name + '.npz')
            classifier = IconCnn4Classifier.load(path)
            if classifier.model.architecture != 'skibo-icon-conv3-v2':
                raise ValueError(f'Unexpected architecture: {path}')
            model = graph(classifier.model.parameters, name, classifier.classes)
            candidate = Path(tmp) / (name + '.onnx')
            onnx.save(model, candidate)
            session = ort.InferenceSession(candidate.read_bytes(), providers=['CPUExecutionProvider'])
            expected = probabilities(classifier.model.forward(batch, training=False))
            actual, = session.run(None, {'rgb': batch})
            np.testing.assert_allclose(actual, expected, atol=1e-5, rtol=0, equal_nan=False)
            np.testing.assert_array_equal(actual.argmax(1), expected.argmax(1))
            target = output / candidate.name
            candidate.replace(target)
            print(path, hashlib.sha256(path.read_bytes()).hexdigest(), '->', target,
                  f'n={len(batch)} max_abs={np.max(np.abs(actual - expected)):.9g}')


if __name__ == '__main__':
    main()
