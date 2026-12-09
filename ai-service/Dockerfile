FROM python:3.12-slim
WORKDIR /app
COPY ai-service/requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt
COPY ai-service/*.py .
RUN python train.py && useradd --system --no-create-home matcher
USER matcher
EXPOSE 8010
CMD ["python","-m","uvicorn","app:app","--host","0.0.0.0","--port","8010"]
