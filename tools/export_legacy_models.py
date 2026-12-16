"""python tools/export_legacy_models.py PATH_TO_v91

Exports FP32 and INT8 ONNX models from v91's special_kibo_cnn / world_buoy_cnn,
stages v91's FP32 & INT8 OpenVINO IR assets into %LOCALAPPDATA%/APAP-Next/data/models,
and writes a SHA256 manifest for integrity verification.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import sys
from tempfile import TemporaryDirectory

import cv2
import numpy as np
import onnx
from onnx import helper as h, numpy_helper
import onnxruntime as ort
from onnxruntime.quantization import QuantType, quantize_dynamic


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open('rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            digest.update(chunk)
    return digest.hexdigest()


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
    h.set_model_props(model, {'classes': ','.join(classes), 'source': name, 'precision': 'fp32'})
    onnx.checker.check_model(model)
    return model


def export_int8(fp32_path: Path, int8_path: Path, name: str, classes, batch, expected_argmax):
    quantize_dynamic(
        model_input=str(fp32_path),
        model_output=str(int8_path),
        weight_type=QuantType.QUInt8,
        op_types_to_quantize=['Gemm', 'MatMul'],
    )
    q_model = onnx.load(str(int8_path))
    h.set_model_props(q_model, {'classes': ','.join(classes), 'source': name, 'precision': 'int8'})
    onnx.checker.check_model(q_model)
    onnx.save(q_model, str(int8_path))
    session = ort.InferenceSession(int8_path.read_bytes(), providers=['CPUExecutionProvider'])
    actual, = session.run(None, {'rgb': batch})
    np.testing.assert_array_equal(actual.argmax(1), expected_argmax)
    return float(np.max(np.abs(actual)))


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
    patches = []
    for file in ('egg_icon_rgba', 'special_kibo_core8_source', 'egg_world_buoy_rgba', 'special_world_buoy_rgba'):
        bgr = cv2.imdecode(np.fromfile(assets / (file + '.png'), np.uint8), cv2.IMREAD_COLOR)
        patches.append(cv2.resize(bgr, (32, 32), interpolation=cv2.INTER_AREA))
    batch = np.stack(patches)[:, :, :, ::-1].transpose(0, 3, 1, 2).astype(np.float32) / 255

    manifest = {'version': 1, 'models': []}

    with TemporaryDirectory(dir=output) as tmp:
        tmp_dir = Path(tmp)
        for name in ('special_kibo_cnn', 'world_buoy_cnn'):
            path = assets / (name + '.npz')
            classifier = IconCnn4Classifier.load(path)
            if classifier.model.architecture != 'skibo-icon-conv3-v2':
                raise ValueError(f'Unexpected architecture: {path}')
            model = graph(classifier.model.parameters, name, classifier.classes)
            fp32_tmp = tmp_dir / f'{name}.onnx'
            onnx.save(model, fp32_tmp)
            session = ort.InferenceSession(fp32_tmp.read_bytes(), providers=['CPUExecutionProvider'])
            expected = probabilities(classifier.model.forward(batch, training=False))
            actual, = session.run(None, {'rgb': batch})
            np.testing.assert_allclose(actual, expected, atol=1e-5, rtol=0, equal_nan=False)
            np.testing.assert_array_equal(actual.argmax(1), expected.argmax(1))

            int8_tmp = tmp_dir / f'{name}_int8.onnx'
            export_int8(fp32_tmp, int8_tmp, name, classifier.classes, batch, expected.argmax(1))

            fp32_target = output / fp32_tmp.name
            int8_target = output / int8_tmp.name
            fp32_tmp.replace(fp32_target)
            int8_tmp.replace(int8_target)

            manifest['models'].append({
                'name': name, 'precision': 'fp32', 'format': 'onnx',
                'file': fp32_target.name, 'bytes': fp32_target.stat().st_size,
                'sha256': sha256_file(fp32_target),
            })
            manifest['models'].append({
                'name': name, 'precision': 'int8', 'format': 'onnx',
                'file': int8_target.name, 'bytes': int8_target.stat().st_size,
                'sha256': sha256_file(int8_target),
            })
            print(f'OK {name}: fp32={fp32_target.stat().st_size}B int8={int8_target.stat().st_size}B max_abs={np.max(np.abs(actual - expected)):.3e}')

    # Stage v91 OpenVINO FP32 & INT8 IR models if present locally (external user data dir, never in git).
    ov_dir = output / 'openvino'
    ov_dir.mkdir(parents=True, exist_ok=True)
    for stem, precision in (
        ('special_kibo_cnn_v2', 'fp32'),
        ('special_kibo_cnn_v2_int8', 'int8'),
        ('heading_tinyconv_v1', 'fp32'),
    ):
        xml_src, bin_src = assets / f'{stem}.xml', assets / f'{stem}.bin'
        if not (xml_src.exists() and bin_src.exists()):
            continue
        xml_dst, bin_dst = ov_dir / xml_src.name, ov_dir / bin_src.name
        shutil.copy2(xml_src, xml_dst)
        shutil.copy2(bin_src, bin_dst)
        manifest['models'].append({
            'name': stem, 'precision': precision, 'format': 'openvino',
            'file': f'openvino/{xml_dst.name}', 'bytes': bin_dst.stat().st_size,
            'sha256': sha256_file(bin_dst),
        })
        print(f'OK openvino {stem} ({precision}): {bin_dst.stat().st_size}B')

    manifest_path = output / 'manifest.json'
    manifest_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding='utf-8')
    print(f'MANIFEST: {manifest_path} ({len(manifest["models"])} entries)')


if __name__ == '__main__':
    main()
