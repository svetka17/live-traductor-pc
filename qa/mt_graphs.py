"""Offline instrumentation test. Tiny local graphs select a fixed ID, never translate.
Run from repo root with onnx 1.19.1 and sentencepiece 0.2.1. No downloaded models.
"""
import io
import json
from pathlib import Path
import subprocess
import tempfile

import onnx
from onnx import helper as h, TensorProto as T
import sentencepiece as sp


def graph(folder, name, nodes, inputs, out, shape, initializers=()):
    data = h.make_graph(nodes, name, inputs, [h.make_tensor_value_info(out, T.FLOAT, shape)], list(initializers))
    model = h.make_model(data, ir_version=9, opset_imports=[h.make_opsetid("", 17)])
    onnx.checker.check_model(model)
    onnx.save(model, folder / (name + "_model_quantized.onnx"))


def create(folder, size, steps, tokenizer):
    folder.mkdir()
    (folder / "source.spm").write_bytes(tokenizer)
    # Every input piece maps to <unk> except the appended EOS.
    words = {"</s>": 0, "<unk>": 1, "▁TEST": 2, "<pad>": size-1}
    words.update({f"unused_{i}": i for i in range(3, size-1)})
    (folder / "vocab.json").write_text(json.dumps(words), encoding="utf8")
    def ids(name):
        return h.make_tensor_value_info(name, T.INT64, [1, None])
    graph(folder, "encoder", [h.make_node("Cast", ["input_ids"], ["last_hidden_state"], to=T.FLOAT)],
          [ids("input_ids"), ids("attention_mask")], "last_hidden_state", [1, None])
    def logits(name, idx):
        x = [0.] * size
        x[idx] = 1.
        x[-1] = 2.  # pad must remain excluded
        return h.make_tensor(name, T.FLOAT, [1, 1, size], x)
    graph(folder, "decoder", [
        h.make_node("Shape", ["input_ids"], ["shape"]),
        h.make_node("Gather", ["shape", "one"], ["length"]),
        h.make_node("Greater", ["length", "steps"], ["done"]),
        h.make_node("Where", ["done", "end", "word"], ["logits"])],
        [ids("input_ids"), ids("encoder_attention_mask"),
         h.make_tensor_value_info("encoder_hidden_states", T.FLOAT, [1, None])],
        "logits", [1, 1, size], [h.make_tensor("one", T.INT64, [], [1]),
        h.make_tensor("steps", T.INT64, [], [steps]), logits("word", 2), logits("end", 0)])


with tempfile.TemporaryDirectory() as name:
    folder = Path(name)
    data = io.BytesIO()
    sp.SentencePieceTrainer.train(sentence_iterator=iter(["test uno", "test dos", "test abc"]),
        model_writer=data, vocab_size=24, hard_vocab_limit=False, minloglevel=2)
    for lang, size, steps in [("en",62518,2), ("es",63430,1), ("empty",62518,0), ("limit",62518,129)]:
        create(folder / lang, size, steps, data.getvalue())
    subprocess.run(["dotnet","run","--project","qa/Conversation","-c","Release","--no-build",
                    "--mt-probe",str(folder)],check=True)
